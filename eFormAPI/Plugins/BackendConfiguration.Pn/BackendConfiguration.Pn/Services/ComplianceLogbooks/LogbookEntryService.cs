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
    ILogger<LogbookEntryService> logger)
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
            foreach (var field in fields)
            {
                if (facts.TryGetValue(field.Id, out var fact))
                {
                    ControlFieldWire.Apply(field, fact);
                }
            }

            var (name, description) = texts.GetValueOrDefault(template.CheckListId, (string.Empty, string.Empty));
            var logbook = new Wire.Logbook
            {
                Id = template.Id.ToString(CultureInfo.InvariantCulture),
                Name = name,
                Description = description,
                Etag = LogbookEntrySteps.Etag(template.Id, template.Version, template.UpdatedAt,
                    stamps.GetValueOrDefault(template.CheckListId))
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

        entry ??= await InsertEntryAsync(key, sdkSiteId, propertyId, templateId, placementId, request.ClientTsUnix,
            ct).ConfigureAwait(false);
        if (entry.SdkSiteId != sdkSiteId || entry.PropertyId != propertyId || entry.ControlTemplateId != templateId)
        {
            // A concurrent create of another worker or place won the key.
            throw KeyInUse();
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var language = await SiteLanguageAsync(sdk, sdkSiteId, ct).ConfigureAwait(false);
        if (entry.MicrotingSdkCaseId == 0)
        {
            await CreateCaseAsync(core, sdk, entry, formId, language, ct).ConfigureAwait(false);
        }

        await WriteValuesAsync(core, sdk, entry, request.FieldValues, language).ConfigureAwait(false);
        await WriteCommentAsync(sdk, entry, request).ConfigureAwait(false);
        return Reply(entry, replayed: false);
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
        int placementId, long clientTsUnix, CancellationToken ct)
    {
        var entry = new LogbookEntry
        {
            ClientKey = key,
            ControlTemplateId = templateId,
            LogbookPlacementId = placementId,
            PropertyId = propertyId,
            SdkSiteId = sdkSiteId,
            State = LogbookEntryState.Open,
            ClientCreatedAt = clientTsUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(clientTsUnix).UtcDateTime : null
        };
        try
        {
            await entry.Create(dbContext).ConfigureAwait(false);
            return entry;
        }
        catch (DbUpdateException e) when (BackendAdhoc.AdhocIdempotency.IsDuplicateKey(e))
        {
            // The winner may still be creating the case: retrying then resumes, never makes a second case.
            dbContext.ChangeTracker.Clear();
            var winner = await EntryByKeyAsync(key, ct).ConfigureAwait(false);
            return winner is { MicrotingSdkCaseId: > 0 }
                ? winner
                : throw new RpcException(new Status(StatusCode.Aborted, "entry_key is being created; retry."));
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
    private async Task WriteCommentAsync(MicrotingDbContext sdk, LogbookEntry entry,
        Wire.CreateLogbookEntryRequest request)
    {
        var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId).ConfigureAwait(false);
        var envelope = SdkCaseEnvelopes.TryParse(sdkCase.Custom) ?? new SdkCaseEnvelope();
        var comment = request.Comment?.Trim() ?? string.Empty;
        envelope.EventComment = comment.Length == 0
            ? null
            : new SdkCaseCommentBody
            {
                Text = comment,
                TsUnix = request.ClientTsUnix > 0 ? request.ClientTsUnix : DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
        SdkCaseEnvelopes.AddAppliedRequest(envelope, entry.ClientKey, LogbookEntrySteps.CreateOperation, string.Empty);
        sdkCase.Custom = SdkCaseEnvelopes.SerializeOrEmpty(envelope);
        await sdkCase.Update(sdk).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ UploadEntryPhoto

    /// <summary>
    /// One photo of an entry's Picture (or Signature) field, stored as Events.UploadPhoto stores it, with a value row
    /// on the entry's case. <paramref name="bytes"/> holds the image (the RPC reads and caps the stream). A repeated
    /// request_id answers the stored id.
    /// </summary>
    public async Task<Wire.UploadEntryPhotoResponse> UploadPhotoAsync(int sdkSiteId, Wire.UploadEntryPhotoMeta meta,
        MemoryStream bytes, CancellationToken ct = default)
    {
        await RequireSwitchAsync(ct).ConfigureAwait(false);
        var entry = await OwnEntryAsync(sdkSiteId, meta.EntryKey, ct).ConfigureAwait(false);
        await RequireAccessAsync(sdkSiteId, entry.PropertyId, ct).ConfigureAwait(false);
        if (entry.State == LogbookEntryState.Submitted)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The entry is already submitted."));
        }

        if (entry.MicrotingSdkCaseId == 0)
        {
            throw CreateNotFinished();
        }

        var extension = SdkCasePhotoStorage.ExtensionOf(meta.ContentType?.Trim() ?? string.Empty)
                        ?? throw new RpcException(new Status(StatusCode.InvalidArgument,
                            "content_type must be image/jpeg, image/jpg, or image/png."));
        if (bytes.Length == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "UploadEntryPhoto contained no image bytes."));
        }

        var requestId = meta.RequestId?.Trim() ?? string.Empty;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId, ct).ConfigureAwait(false);
        if (requestId.Length > 0 && SdkCaseEnvelopes.FindAppliedRequest(SdkCaseEnvelopes.TryParse(sdkCase.Custom),
                requestId, LogbookEntrySteps.UploadOperation) is { } applied)
        {
            return new Wire.UploadEntryPhotoResponse { StorageId = applied.Result, Replayed = true };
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

        bytes.Position = 0;
        var uploaded = await SdkCasePhotoStorage.PutAsync(core, sdk, bytes, extension, PutFileToS3StorageAsync, logger)
            .ConfigureAwait(false);
        await new Microting.eForm.Infrastructure.Data.Entities.FieldValue
        {
            FieldId = field.Id,
            CaseId = sdkCase.Id,
            CheckListId = field.CheckListId,
            WorkerId = sdkCase.WorkerId,
            DoneAt = DateTime.UtcNow,
            UploadedDataId = uploaded.Id
        }.Create(sdk).ConfigureAwait(false);

        var storageId = uploaded.Id.ToString(CultureInfo.InvariantCulture);
        if (requestId.Length > 0)
        {
            var envelope = SdkCaseEnvelopes.TryParse(sdkCase.Custom) ?? new SdkCaseEnvelope();
            SdkCaseEnvelopes.AddAppliedRequest(envelope, requestId, LogbookEntrySteps.UploadOperation, storageId);
            sdkCase.Custom = SdkCaseEnvelopes.SerializeOrEmpty(envelope);
            await sdkCase.Update(sdk).ConfigureAwait(false);
        }

        return new Wire.UploadEntryPhotoResponse { StorageId = storageId };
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
        var entry = await OwnEntryAsync(sdkSiteId, request.EntryKey, ct).ConfigureAwait(false);
        await RequireAccessAsync(sdkSiteId, entry.PropertyId, ct).ConfigureAwait(false);
        if (entry.State == LogbookEntryState.Submitted)
        {
            await entryRules.ProcessSubmittedAsync(entry.Id, CancellationToken.None).ConfigureAwait(false);
            return Reply(entry, replayed: true);
        }

        if (entry.MicrotingSdkCaseId == 0 || !await CreateRecordedAsync(entry, ct).ConfigureAwait(false))
        {
            throw CreateNotFinished();
        }

        var doneAt = request.ClientTsUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(request.ClientTsUnix).UtcDateTime
            : DateTime.UtcNow;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using (var sdk = core.DbContextHelper.GetDbContext())
        {
            var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == entry.MicrotingSdkCaseId, ct).ConfigureAwait(false);
            SdkCaseCompletion.MarkDone(sdkCase, doneAt, sdkSiteId);
            await sdkCase.Update(sdk).ConfigureAwait(false);
        }

        entry.State = LogbookEntryState.Submitted;
        entry.SubmittedAt = DateTime.UtcNow;
        await entry.Update(dbContext).ConfigureAwait(false);

        // The entry is written: a client that disconnects must not cut its rules in half.
        await entryRules.ProcessSubmittedAsync(entry.Id, CancellationToken.None).ConfigureAwait(false);
        return Reply(entry, replayed: false);
    }

    // ------------------------------------------------------------------ helpers

    private async Task RequireSwitchAsync(CancellationToken ct)
    {
        if (!await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "Logbooks are not enabled."));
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
        return SdkCaseEnvelopes.FindAppliedRequest(SdkCaseEnvelopes.TryParse(custom ?? string.Empty), entry.ClientKey,
            LogbookEntrySteps.CreateOperation) != null;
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
