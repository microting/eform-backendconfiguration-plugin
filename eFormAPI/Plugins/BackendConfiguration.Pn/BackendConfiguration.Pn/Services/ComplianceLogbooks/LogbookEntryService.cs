#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendAdhoc = BackendConfigurationAdhocService;
using ControlRules;
using global::Grpc.Core;
using GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using SdkCases;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;
using Wire = BackendConfiguration.Pn.Grpc.Logbook;
using WireEvents = BackendConfiguration.Pn.Grpc.Events;

/// <summary>
/// The work of the LogbookGrpc RPCs (L3), reachable without gRPC. Refusals are <see cref="RpcException"/>s with the
/// status the RPC answers. Every call first answers UNIMPLEMENTED while <see cref="LogbooksSwitch"/> is off, and asks
/// <see cref="ILogbookWorkerAccess"/> (the M6 hook) for the property, the only access check of the logbook code.
/// <para>An entry is a local SDK case (<c>CaseCreateLocalOnly</c>, no folder, no deploy) plus its
/// <c>LogbookEntries</c> row. It creates no Compliance, AreaRulePlanning, ItemPlanning, PlanningCase(Site), calendar
/// row or folder. Its answers are written as SetFieldValue writes them, its comment into the case's envelope where the
/// rule run reads it, and its photos are stored as Events.UploadPhoto stores them.</para>
/// </summary>
public sealed class LogbookEntryService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IControlFormFields controlFormFields,
    ILogbookWorkerAccess workerAccess,
    ILogbookEntryRules entryRules,
    ILogger<LogbookEntryService> logger,
    // C1: the request, for the app's "x-client-capabilities" header (ClientRules). Null: today's wire.
    Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Writes one photo object to storage; a test replaces it (the SDK's S3 client is process-static).</summary>
    internal Func<eFormCore.Core, Stream, string, Task> PutFileToS3StorageAsync { get; set; } =
        (core, stream, fileName) => core.PutFileToS3Storage(stream, fileName);

    // ------------------------------------------------------------------ ListLogbooks

    public async Task<Wire.ListLogbooksResponse> ListAsync(int sdkSiteId, int? siteLanguageId, string propertyIdText,
        CancellationToken ct = default)
    {
        await RequireSwitchAsync(ct).ConfigureAwait(false);
        var propertyId = ParseId(propertyIdText, "property_id");
        await RequireAccessAsync(sdkSiteId, propertyId, ct).ConfigureAwait(false);

        var templates = await (from placement in dbContext.LogbookPlacements.AsNoTracking()
                               join template in dbContext.ControlTemplates.AsNoTracking()
                                   on placement.ControlTemplateId equals template.Id
                               where placement.PropertyId == propertyId && placement.WorkflowState != Removed
                                     && template.WorkflowState != Removed && template.Type == ControlTemplateType.Logbook
                                     && template.CheckListId > 0
                               select new { template.Id, template.CheckListId, template.Version, template.UpdatedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        var response = new Wire.ListLogbooksResponse();
        if (templates.Count == 0)
        {
            return response;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var language = await LanguageAsync(sdk, siteLanguageId, ct).ConfigureAwait(false);
        var danishId = await ComplianceStatus.ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var formIds = templates.Select(x => x.CheckListId).ToList();
        var texts = await LogbookNames.TextsAsync(sdk, formIds, [language.Id, danishId], ct).ConfigureAwait(false);
        var stamps = await controlFormFields.ReadRuleStampsAsync(formIds, ct).ConfigureAwait(false);
        // C1: an app that announced field_rules_2 gets the limit operators and follow-up details, under its own etag.
        var announces = ClientRules.Announces(httpContextAccessor?.HttpContext);

        var logbooks = new List<Wire.Logbook>();
        foreach (var template in templates)
        {
            // The form itself, not a case: a logbook has no frequency, so every field is always shown.
            var form = await core.ReadeForm(template.CheckListId, language).ConfigureAwait(false);
            var fields = new List<WireEvents.FormField>();
            foreach (var element in form?.ElementList ?? [])
            {
                EventsGrpcService.CollectFieldsFromElement(element, fields);
            }

            var facts = await controlFormFields
                .ReadAsync(fields.Select(x => x.Id).Distinct().ToList(), language.Id, withRules: true, ct)
                .ConfigureAwait(false);
            var rules2 = announces
                ? await ClientRulesWire.ReadAsync(sdk, ControlFollowUpGroups.TagIdsOf(facts.Values), ct)
                    .ConfigureAwait(false)
                : null;
            foreach (var field in fields)
            {
                if (facts.TryGetValue(field.Id, out var fact))
                {
                    ControlFieldWire.Apply(field, fact, rules2);
                }
            }

            var (name, description) = texts.GetValueOrDefault(template.CheckListId, (string.Empty, string.Empty));
            var stamp = stamps.GetValueOrDefault(template.CheckListId);
            var logbook = new Wire.Logbook
            {
                Id = template.Id.ToString(CultureInfo.InvariantCulture),
                Name = name,
                Description = description,
                Etag = LogbookEntrySteps.Etag(template.Id, template.Version, template.UpdatedAt,
                    announces ? stamp + "|" + ClientRules.FieldRules2 : stamp)
            };
            logbook.Fields.AddRange(fields);
            logbooks.Add(logbook);
        }

        response.Logbooks.AddRange(logbooks.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => int.Parse(x.Id, CultureInfo.InvariantCulture)));
        return response;
    }

    // ------------------------------------------------------------------ CreateLogbookEntry

    public async Task<Wire.LogbookEntryResponse> CreateAsync(int sdkSiteId, Wire.CreateLogbookEntryRequest request,
        CancellationToken ct = default)
    {
        await RequireSwitchAsync(ct).ConfigureAwait(false);
        var key = RequireKey(request.EntryKey);
        var propertyId = ParseId(request.PropertyId, "property_id");
        var templateId = ParseId(request.LogbookId, "logbook_id");
        var clientAt = LogbookEntrySteps.ClientTime(request.ClientTsUnix, DateTime.UtcNow, "client_ts_unix");
        await RequireAccessAsync(sdkSiteId, propertyId, ct).ConfigureAwait(false);

        var entry = await EntryByKeyAsync(key, ct).ConfigureAwait(false);
        switch (LogbookEntrySteps.Decide(entry, sdkSiteId, propertyId, templateId,
                    entry != null && await CreateRecordedAsync(entry, ct).ConfigureAwait(false)))
        {
            case LogbookCreateDecision.KeyInUse:
                throw KeyInUse();
            case LogbookCreateDecision.Replay:
                return Reply(entry!, replayed: true);
        }

        var (placementId, formId) = await RequireCurrentFormAsync(propertyId, templateId, request, ct)
            .ConfigureAwait(false);
        logger.LogInformation(
            "CreateLogbookEntry: entry {EntryKey} on logbook {TemplateId} (etag {Etag}) at property {PropertyId}",
            key, templateId, request.LogbookEtag, propertyId);

        entry ??= await InsertEntryAsync(key, sdkSiteId, propertyId, templateId, placementId, clientAt, ct)
            .ConfigureAwait(false);

        // Steps 3-5 under the entry's lock: a concurrent create of the same key waits, then finds the case and the
        // marker and replays, so an entry never gets two cases.
        return await WithEntryLockAsync(entry, async () =>
        {
            switch (LogbookEntrySteps.Decide(entry, sdkSiteId, propertyId, templateId,
                        await CreateRecordedAsync(entry, ct).ConfigureAwait(false)))
            {
                case LogbookCreateDecision.KeyInUse:
                    // A concurrent create of another worker or place won the key.
                    throw KeyInUse();
                case LogbookCreateDecision.Replay:
                    return Reply(entry, replayed: true);
            }

            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdk = core.DbContextHelper.GetDbContext();
            var language = await SiteLanguageAsync(sdk, sdkSiteId, ct).ConfigureAwait(false);
            if (entry.MicrotingSdkCaseId == 0)
            {
                await CreateCaseAsync(core, sdk, entry, formId, language, ct).ConfigureAwait(false);
            }

            await WriteValuesAsync(core, sdk, entry, request.FieldValues, language).ConfigureAwait(false);
            await WriteCommentAsync(sdk, entry, request.Comment, clientAt).ConfigureAwait(false);
            return Reply(entry, replayed: false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Step 1: the placement is live, the template is a live Logbook and every field_id is a field of the current
    /// form; anything else is FAILED_PRECONDITION "logbook changed" (the app refetches and keeps its draft). The
    /// field check alone decides: logbook_etag is only logged.
    /// </summary>
    private async Task<(int PlacementId, int FormId)> RequireCurrentFormAsync(int propertyId, int templateId,
        Wire.CreateLogbookEntryRequest request, CancellationToken ct)
    {
        var placed = await (from placement in dbContext.LogbookPlacements.AsNoTracking()
                            join template in dbContext.ControlTemplates.AsNoTracking()
                                on placement.ControlTemplateId equals template.Id
                            where placement.PropertyId == propertyId && placement.ControlTemplateId == templateId
                                  && placement.WorkflowState != Removed && template.WorkflowState != Removed
                                  && template.Type == ControlTemplateType.Logbook && template.CheckListId > 0
                            select new { PlacementId = placement.Id, template.CheckListId })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (placed == null)
        {
            throw LogbookChanged();
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var formFieldIds = (await FormFieldIdsAsync(sdk, placed.CheckListId, ct).ConfigureAwait(false)).ToHashSet();
        if (!request.FieldValues.All(x => formFieldIds.Contains(x.FieldId)))
        {
            throw LogbookChanged();
        }

        return (placed.PlacementId, placed.CheckListId);
    }

    /// <summary>Step 2: the entry, Open. A concurrent create with the same key wins: its row is answered.</summary>
    private async Task<LogbookEntry> InsertEntryAsync(string key, int sdkSiteId, int propertyId, int templateId,
        int placementId, DateTime? clientCreatedAt, CancellationToken ct)
    {
        var entry = new LogbookEntry
        {
            ClientKey = key,
            ControlTemplateId = templateId,
            LogbookPlacementId = placementId,
            PropertyId = propertyId,
            SdkSiteId = sdkSiteId,
            State = LogbookEntryState.Open,
            ClientCreatedAt = clientCreatedAt
        };
        try
        {
            await entry.Create(dbContext).ConfigureAwait(false);
            return entry;
        }
        catch (DbUpdateException e) when (BackendAdhoc.AdhocIdempotency.IsDuplicateKey(e))
        {
            // The winner's row; the entry lock decides who makes the case.
            dbContext.ChangeTracker.Clear();
            return await EntryByKeyAsync(key, ct).ConfigureAwait(false)
                   ?? throw new RpcException(new Status(StatusCode.Aborted, "entry_key is being created; retry."));
        }
    }

    /// <summary>Step 3: the local case of the form, for the worker's site; no folder and no deploy.</summary>
    private async Task CreateCaseAsync(eFormCore.Core core, MicrotingDbContext sdk, LogbookEntry entry, int formId,
        Microting.eForm.Infrastructure.Data.Entities.Language language, CancellationToken ct)
    {
        var siteUid = await sdk.Sites.AsNoTracking().Where(x => x.Id == entry.SdkSiteId)
            .Select(x => x.MicrotingUid).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "The worker's site has no uid."));
        var mainElement = await core.ReadeForm(formId, language).ConfigureAwait(false);
        // As EventDeployService: EndDate must be in the future for the SDK to accept the case.
        mainElement.StartDate = DateTime.UtcNow;
        mainElement.EndDate = DateTime.UtcNow.Date.AddDays(2).AddTicks(-1);
        var caseId = await core.CaseCreateLocalOnly(mainElement, "", siteUid, null).ConfigureAwait(false)
                     ?? throw new RpcException(new Status(StatusCode.Unavailable,
                         "The entry's case could not be created right now; retry."));
        entry.MicrotingSdkCaseId = caseId;
        entry.CheckListId = await sdk.Cases.AsNoTracking().Where(x => x.Id == caseId)
            .Select(x => x.CheckListId ?? formId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        await entry.Update(dbContext).ConfigureAwait(false);
    }

    /// <summary>Step 4: the answers, as SetFieldValue writes them (<see cref="SdkCaseFieldWriter"/>), in one update.</summary>
    private async Task WriteValuesAsync(eFormCore.Core core, MicrotingDbContext sdk, LogbookEntry entry,
        IEnumerable<WireEvents.FieldValueWrite> values,
        Microting.eForm.Infrastructure.Data.Entities.Language language)
    {
        // As CompleteEvent: CaseRead materialises the case's value rows (a local case has none until it is read).
        await core.CaseRead(entry.MicrotingSdkCaseId, language).ConfigureAwait(false);
        var pairs = new List<string>();
        foreach (var value in values)
        {
            var rowId = await SdkCaseFieldWriter.ValueRowIdAsync(sdk, entry.MicrotingSdkCaseId, value.FieldId)
                .ConfigureAwait(false);
            if (rowId == 0)
            {
                logger.LogWarning("CreateLogbookEntry: case {CaseId} has no value row of field {FieldId}; not written",
                    entry.MicrotingSdkCaseId, value.FieldId);
                continue;
            }

            var type = await SdkCaseFieldWriter.FieldTypeNameAsync(sdk, value.FieldId).ConfigureAwait(false);
            var canonical = await SdkCaseFieldWriter.CanonicalizeAsync(sdk, value.FieldId, type,
                value.Value ?? string.Empty, language.Id).ConfigureAwait(false);
            pairs.Add($"{rowId}|{canonical}");
        }

        if (pairs.Count > 0 &&
            !await SdkCaseFieldWriter.ApplyAsync(core, entry.MicrotingSdkCaseId, pairs, language).ConfigureAwait(false))
        {
            logger.LogError("CreateLogbookEntry: Core.CaseUpdate returned false for entry {EntryId} (case {CaseId})",
                entry.Id, entry.MicrotingSdkCaseId);
            throw new RpcException(new Status(StatusCode.Unavailable,
                "The entry's answers could not be written right now; retry."));
        }
    }

    /// <summary>
    /// Step 5: the comment in the case's envelope, where the rule run reads it, together with the record that the
    /// create is complete (a repeat is then a replay).
    /// </summary>
    private async Task WriteCommentAsync(MicrotingDbContext sdk, LogbookEntry entry, string? requestComment,
        DateTime? clientAt)
    {
        var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId).ConfigureAwait(false);
        var envelope = SdkCaseEnvelopes.TryParse(sdkCase.Custom) ?? new SdkCaseEnvelope();
        var comment = requestComment?.Trim() ?? string.Empty;
        envelope.EventComment = comment.Length == 0
            ? null
            : new SdkCaseCommentBody
            {
                Text = comment,
                TsUnix = new DateTimeOffset(clientAt ?? DateTime.UtcNow, TimeSpan.Zero).ToUnixTimeSeconds()
            };
        envelope.LogbookCreatedKey = entry.ClientKey;
        sdkCase.Custom = SdkCaseEnvelopes.SerializeOrEmpty(envelope);
        await sdkCase.Update(sdk).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ UploadEntryPhoto

    /// <summary>
    /// What <see cref="AuthorizeUploadAsync"/> allowed: the photo's entry, field and format. A free photo (LB-G5) has
    /// field 0, the form's page as <paramref name="FieldCheckListId"/> and the client's time as
    /// <paramref name="FreeAt"/> (null for a field photo).
    /// </summary>
    public sealed record LogbookUpload(LogbookEntry Entry, int FieldId, int? FieldCheckListId, string Extension,
        string RequestId, Wire.UploadEntryPhotoResponse? Replay, DateTime? FreeAt = null);

    /// <summary>
    /// One photo of an entry's Picture (or Signature) field, or a free photo: <see cref="AuthorizeUploadAsync"/> then
    /// <see cref="StoreUploadAsync"/>. <paramref name="bytes"/> holds the image. For tests: the RPC calls the two
    /// steps itself, so it authorises before it reads any byte.
    /// </summary>
    internal async Task<Wire.UploadEntryPhotoResponse> UploadPhotoAsync(int sdkSiteId, Wire.UploadEntryPhotoMeta meta,
        MemoryStream bytes, CancellationToken ct = default) =>
        await StoreUploadAsync(await AuthorizeUploadAsync(sdkSiteId, meta, ct).ConfigureAwait(false), bytes, ct)
            .ConfigureAwait(false);

    /// <summary>
    /// Every check of an upload that needs no image byte, run on the meta chunk before the RPC reads the bytes:
    /// the switch, the caller, free and field_id, the caller's own Open entry with a finished create, the property, the
    /// content type, the field (none for a free photo), the photo cap. A repeated request_id comes back as
    /// <see cref="LogbookUpload.Replay"/>.
    /// </summary>
    public async Task<LogbookUpload> AuthorizeUploadAsync(int sdkSiteId, Wire.UploadEntryPhotoMeta meta,
        CancellationToken ct = default)
    {
        await RequireSwitchAsync(ct).ConfigureAwait(false);
        RequireCaller(sdkSiteId);
        var free = LogbookEntrySteps.FreePhoto(meta.Free, meta.FieldId);
        var entry = await OwnEntryAsync(sdkSiteId, meta.EntryKey, ct).ConfigureAwait(false);
        await RequireAccessAsync(sdkSiteId, entry.PropertyId, ct).ConfigureAwait(false);
        RequireOpen(entry);
        if (entry.MicrotingSdkCaseId == 0)
        {
            throw CreateNotFinished();
        }

        var extension = SdkCasePhotoStorage.ExtensionOf(meta.ContentType?.Trim() ?? string.Empty)
                        ?? throw new RpcException(new Status(StatusCode.InvalidArgument,
                            "content_type must be image/jpeg, image/jpg, or image/png."));
        var requestId = meta.RequestId?.Trim() ?? string.Empty;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var custom = await sdk.Cases.AsNoTracking().Where(x => x.Id == entry.MicrotingSdkCaseId)
            .Select(x => x.Custom).SingleAsync(ct).ConfigureAwait(false);
        if (ReplayOf(custom, requestId) is { } replay)
        {
            return new LogbookUpload(entry, meta.FieldId, null, extension, requestId, replay);
        }

        if (free)
        {
            var now = DateTime.UtcNow;
            var freeAt = LogbookEntrySteps.ClientTime(meta.ClientTsUnix, now, "client_ts_unix") ?? now;
            // The form's page: the SDK's case read shows a page's extras.
            var pageId = await ComplianceTemplates.ComplianceFormWriter.PageIdAsync(sdk, entry.CheckListId, ct)
                .ConfigureAwait(false);
            await RequirePhotoRoomAsync(sdk, entry, ct).ConfigureAwait(false);
            return new LogbookUpload(entry, 0, pageId, extension, requestId, null, freeAt);
        }

        var field = await sdk.Fields.AsNoTracking()
            .Where(f => f.Id == meta.FieldId && f.WorkflowState != Removed
                        && (f.FieldType.Type == FieldTypes.Picture || f.FieldType.Type == FieldTypes.Signature))
            .Select(f => new { f.Id, f.CheckListId })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var formFieldIds = await FormFieldIdsAsync(sdk, entry.CheckListId, ct).ConfigureAwait(false);
        if (field == null || !formFieldIds.Contains(field.Id))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"field_id {meta.FieldId} is not a Picture or Signature field of the entry's form."));
        }

        await RequirePhotoRoomAsync(sdk, entry, ct).ConfigureAwait(false);
        return new LogbookUpload(entry, field.Id, field.CheckListId, extension, requestId, null);
    }

    /// <summary>
    /// Stores an authorised photo: the bytes must be an image of the declared format within the size limits; the
    /// storage write runs outside the entry's lock, the attach (value row and request record) inside it, after the
    /// entry is read again and is still Open, the request_id still new and the cap still free.
    /// </summary>
    public async Task<Wire.UploadEntryPhotoResponse> StoreUploadAsync(LogbookUpload upload, MemoryStream bytes,
        CancellationToken ct = default)
    {
        if (upload.Replay != null)
        {
            return upload.Replay;
        }

        if (bytes.Length == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "UploadEntryPhoto contained no image bytes."));
        }

        if (SdkCasePhotoStorage.RefusalOf(bytes.ToArray(), upload.Extension) is { } refusal)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, refusal));
        }

        var entry = upload.Entry;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        bytes.Position = 0;
        var uploaded = await SdkCasePhotoStorage.PutAsync(core, sdk, bytes, upload.Extension, PutFileToS3StorageAsync,
            logger, SdkCasePhotoStorage.PinnedReadSettings(upload.Extension)).ConfigureAwait(false);
        var storageId = uploaded.Id.ToString(CultureInfo.InvariantCulture);

        return await WithEntryLockAsync(entry, async () =>
        {
            RequireOpen(entry);
            var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId, ct).ConfigureAwait(false);
            if (ReplayOf(sdkCase.Custom, upload.RequestId) is { } replay)
            {
                // A concurrent copy of this request attached first; the bytes just stored stay unreferenced.
                logger.LogInformation("UploadEntryPhoto: request {RequestId} of entry {EntryId} attached concurrently; "
                                      + "UploadedData {UploadedDataId} left unattached", upload.RequestId, entry.Id,
                    uploaded.Id);
                return replay;
            }

            await RequirePhotoRoomAsync(sdk, entry, ct).ConfigureAwait(false);
            if (upload.FreeAt is { } freeAt)
            {
                await LogbookFreePhotos.AddAsync(sdk, sdkCase, upload.FieldCheckListId!.Value, uploaded.Id, freeAt, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                await new Microting.eForm.Infrastructure.Data.Entities.FieldValue
                {
                    FieldId = upload.FieldId,
                    CaseId = sdkCase.Id,
                    CheckListId = upload.FieldCheckListId,
                    WorkerId = sdkCase.WorkerId,
                    DoneAt = DateTime.UtcNow,
                    UploadedDataId = uploaded.Id
                }.Create(sdk).ConfigureAwait(false);
            }

            if (upload.RequestId.Length > 0)
            {
                var envelope = SdkCaseEnvelopes.TryParse(sdkCase.Custom) ?? new SdkCaseEnvelope();
                SdkCaseEnvelopes.AddAppliedRequest(envelope, upload.RequestId, LogbookEntrySteps.UploadOperation,
                    storageId);
                sdkCase.Custom = SdkCaseEnvelopes.SerializeOrEmpty(envelope);
                await sdkCase.Update(sdk).ConfigureAwait(false);
            }

            return new Wire.UploadEntryPhotoResponse { StorageId = storageId };
        }, ct).ConfigureAwait(false);
    }

    private static Wire.UploadEntryPhotoResponse? ReplayOf(string? custom, string requestId) =>
        requestId.Length > 0 && SdkCaseEnvelopes.FindAppliedRequest(SdkCaseEnvelopes.TryParse(custom ?? string.Empty),
            requestId, LogbookEntrySteps.UploadOperation) is { } applied
            ? new Wire.UploadEntryPhotoResponse { StorageId = applied.Result, Replayed = true }
            : null;

    /// <summary>
    /// RESOURCE_EXHAUSTED once the entry holds <see cref="LogbookEntrySteps.MaxPhotosPerEntry"/> photos, its field
    /// photos and its free photos together.
    /// </summary>
    private static async Task RequirePhotoRoomAsync(MicrotingDbContext sdk, LogbookEntry entry, CancellationToken ct)
    {
        var photos = await sdk.FieldValues.AsNoTracking()
            .CountAsync(x => x.CaseId == entry.MicrotingSdkCaseId && x.UploadedDataId != null
                             && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        var freePhotos = await LogbookFreePhotos.Live(sdk, [entry.MicrotingSdkCaseId]).CountAsync(ct)
            .ConfigureAwait(false);
        if (photos + freePhotos >= LogbookEntrySteps.MaxPhotosPerEntry)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted,
                $"An entry takes at most {LogbookEntrySteps.MaxPhotosPerEntry} photos."));
        }
    }

    // ------------------------------------------------------------------ SubmitLogbookEntry

    /// <summary>
    /// Marks the entry's case done (as CompleteEvent does for the SDK case: Status 100, done-at, done-by site), the
    /// entry Submitted, then runs its rules and their follow-ups. An entry is final once submitted; a repeat answers
    /// replayed (and finishes any follow-up a crash left).
    /// </summary>
    public async Task<Wire.LogbookEntryResponse> SubmitAsync(int sdkSiteId, Wire.SubmitLogbookEntryRequest request,
        CancellationToken ct = default)
    {
        await RequireSwitchAsync(ct).ConfigureAwait(false);
        RequireCaller(sdkSiteId);
        var entry = await OwnEntryAsync(sdkSiteId, request.EntryKey, ct).ConfigureAwait(false);
        await RequireAccessAsync(sdkSiteId, entry.PropertyId, ct).ConfigureAwait(false);
        var now = DateTime.UtcNow;
        var doneAt = LogbookEntrySteps.ClientTime(request.ClientTsUnix, now, "client_ts_unix") ?? now;

        // Under the entry's lock, so no photo attaches after the state flips (UploadEntryPhoto re-checks inside it).
        var replayed = await WithEntryLockAsync(entry, async () =>
        {
            if (entry.State == LogbookEntryState.Submitted)
            {
                return true;
            }

            if (entry.MicrotingSdkCaseId == 0 || !await CreateRecordedAsync(entry, ct).ConfigureAwait(false))
            {
                throw CreateNotFinished();
            }

            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await using (var sdk = core.DbContextHelper.GetDbContext())
            {
                var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId, ct)
                    .ConfigureAwait(false);
                SdkCaseCompletion.MarkDone(sdkCase, doneAt, sdkSiteId);
                await sdkCase.Update(sdk).ConfigureAwait(false);
            }

            entry.State = LogbookEntryState.Submitted;
            entry.SubmittedAt = DateTime.UtcNow;
            await entry.Update(dbContext).ConfigureAwait(false);
            return false;
        }, ct).ConfigureAwait(false);

        // The entry is written: a client that disconnects must not cut its rules in half. A repeat finishes any
        // follow-up a crash left.
        await entryRules.ProcessSubmittedAsync(entry.Id, CancellationToken.None).ConfigureAwait(false);
        return Reply(entry, replayed);
    }

    // ------------------------------------------------------------------ helpers

    private async Task RequireSwitchAsync(CancellationToken ct)
    {
        if (!await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "Logbooks are not enabled."));
        }
    }

    /// <summary>How long a call waits for an entry's lock (seconds) before it answers ABORTED.</summary>
    internal int EntryLockTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Runs <paramref name="body"/> under the entry's named lock (create, photo attach and submit of one entry run
    /// one at a time), with the entry read again first; ABORTED "busy" while another call holds it.
    /// </summary>
    private async Task<T> WithEntryLockAsync<T>(LogbookEntry entry, Func<Task<T>> body, CancellationToken ct)
    {
        var name = ComplianceRollouts.ComplianceNamedLocks.LogbookEntryLockNameFor(
            await ComplianceRollouts.ComplianceNamedLocks.DatabaseNameAsync(dbContext, ct).ConfigureAwait(false),
            entry.Id);
        T result = default!;
        if (!await ComplianceRollouts.ComplianceNamedLocks.WithNamedLockAsync(dbContext, name, EntryLockTimeoutSeconds,
                async () =>
                {
                    await dbContext.Entry(entry).ReloadAsync(ct).ConfigureAwait(false);
                    result = await body().ConfigureAwait(false);
                }, ct).ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.Aborted, "The entry is busy; retry."));
        }

        return result;
    }

    private static void RequireCaller(int sdkSiteId)
    {
        if (sdkSiteId <= 0)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "The caller is not a worker."));
        }
    }

    private static void RequireOpen(LogbookEntry entry)
    {
        if (entry.State == LogbookEntryState.Submitted)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The entry is already submitted."));
        }
    }

    private async Task RequireAccessAsync(int sdkSiteId, int propertyId, CancellationToken ct)
    {
        if (sdkSiteId <= 0 || !await workerAccess.CanUseAsync(sdkSiteId, propertyId, ct).ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Caller has no PropertyWorker access to the requested property."));
        }
    }

    /// <summary>The caller's own entry with the key, else NOT_FOUND (also for another worker's entry).</summary>
    private async Task<LogbookEntry> OwnEntryAsync(int sdkSiteId, string? entryKey, CancellationToken ct)
    {
        var entry = await EntryByKeyAsync(RequireKey(entryKey), ct).ConfigureAwait(false);
        return entry != null && entry.SdkSiteId == sdkSiteId
            ? entry
            : throw new RpcException(new Status(StatusCode.NotFound, "No entry with this entry_key."));
    }

    private Task<LogbookEntry?> EntryByKeyAsync(string key, CancellationToken ct) =>
        dbContext.LogbookEntries.FirstOrDefaultAsync(x => x.ClientKey == key, ct);

    /// <summary>Whether the entry's case records a complete create (steps 4-5).</summary>
    private async Task<bool> CreateRecordedAsync(LogbookEntry entry, CancellationToken ct)
    {
        if (entry.MicrotingSdkCaseId == 0)
        {
            return false;
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var custom = await sdk.Cases.AsNoTracking().Where(x => x.Id == entry.MicrotingSdkCaseId)
            .Select(x => x.Custom).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return SdkCaseEnvelopes.TryParse(custom ?? string.Empty)?.LogbookCreatedKey == entry.ClientKey;
    }

    /// <summary>The live fields of a form and its pages.</summary>
    private static Task<List<int>> FormFieldIdsAsync(MicrotingDbContext sdk, int formId, CancellationToken ct) =>
        sdk.Fields.AsNoTracking()
            .Where(f => (f.CheckListId == formId || f.CheckList.ParentId == formId) && f.WorkflowState != Removed)
            .Select(f => f.Id)
            .ToListAsync(ct);

    private static async Task<Microting.eForm.Infrastructure.Data.Entities.Language> SiteLanguageAsync(
        MicrotingDbContext sdk, int sdkSiteId, CancellationToken ct) =>
        await LanguageAsync(sdk, await sdk.Sites.AsNoTracking().Where(x => x.Id == sdkSiteId)
            .Select(x => (int?)x.LanguageId).FirstOrDefaultAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    /// <summary>The given language, else Danish, else the first.</summary>
    private static async Task<Microting.eForm.Infrastructure.Data.Entities.Language> LanguageAsync(
        MicrotingDbContext sdk, int? languageId, CancellationToken ct) =>
        await sdk.Languages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == languageId, ct).ConfigureAwait(false)
        ?? await sdk.Languages.AsNoTracking().FirstOrDefaultAsync(x => x.LanguageCode == "da", ct).ConfigureAwait(false)
        ?? await sdk.Languages.AsNoTracking().FirstAsync(ct).ConfigureAwait(false);

    private static string RequireKey(string? key)
    {
        var trimmed = key?.Trim() ?? string.Empty;
        return trimmed.Length is > 0 and <= LogbookEntrySteps.MaxKeyLength
            ? trimmed
            : throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"entry_key must be 1..{LogbookEntrySteps.MaxKeyLength} characters."));
    }

    private static int ParseId(string? raw, string name) =>
        int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : throw new RpcException(new Status(StatusCode.InvalidArgument, $"{name} must be a positive integer."));

    private static RpcException KeyInUse() =>
        new(new Status(StatusCode.AlreadyExists, "entry_key is already used for another entry."));

    private static RpcException CreateNotFinished() =>
        new(new Status(StatusCode.FailedPrecondition, "The entry's create has not finished."));

    private static RpcException LogbookChanged() =>
        new(new Status(StatusCode.FailedPrecondition, "logbook changed"));

    private static Wire.LogbookEntryResponse Reply(LogbookEntry entry, bool replayed) => new()
    {
        EntryId = entry.Id.ToString(CultureInfo.InvariantCulture),
        State = entry.State == LogbookEntryState.Submitted
            ? Wire.LogbookEntryState.Submitted
            : Wire.LogbookEntryState.Open,
        Replayed = replayed
    };
}
