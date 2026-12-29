#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>
/// Publishes Microting's locked templates (<see cref="ILockedTemplateSource"/>) to this tenant, and updates them in
/// place when a release ships a higher version. Runs when the compliance module is turned on and at each startup.
/// <list type="bullet">
/// <item>Off: one flag read, then return; the SDK is never asked for.</item>
/// <item>On: one query compares the shipped versions with <c>SourceVersion</c>; nothing more when all are current.</item>
/// <item>A new template's row is inserted first, claimed and with <c>CheckListId = 0</c> (so it is in no list, and
/// the unique <c>SourceKey</c> stops a second pod), then the form is created and <c>CheckListId</c> set. Any other
/// row that is behind is claimed with one UPDATE that succeeds for one pod only (a claim older than
/// <see cref="ClaimTimeout"/> is taken over).</item>
/// <item>Fields are matched by key and updated through <see cref="IComplianceFormWriter"/> (Field.Update writes
/// FieldVersions); new keys are created; a dropped key is marked retired and its field is left as it is; a dropped
/// option is kept; rules are replaced. A new key's row is written before its field (pending, <c>FieldId = 0</c>),
/// so a stopped run's field is adopted, never created twice.</item>
/// <item><c>SourceVersion</c> is written last, with the claim cleared, and only once every due text is translated
/// into every language; until then the template stays behind and the next run retries. A run that stops halfway is
/// finished by the next one: every step writes only what differs.</item>
/// </list>
/// Never touched: answers (FieldValues), cases, the form's id, tasks, and copies (they have no SourceKey).
/// </summary>
public sealed class LockedTemplatePublisher(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IComplianceFormWriter formWriter,
    ITemplateTranslationFiller translationFiller,
    ILockedTemplateSource source)
{
    internal static readonly TimeSpan ClaimTimeout = TimeSpan.FromMinutes(10);

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const string DanishCode = "da";
    private const string EnglishCode = "en-US";

    private enum Outcome { Created, Updated, Revived, Skipped }

    private sealed record Languages(int Danish, int? English);

    public async Task<LockedPublishResult> PublishAsync(CancellationToken ct = default)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            return new LockedPublishResult(0, 0, 0, 0);
        }

        var definitions = source.Load();
        var keys = definitions.Select(x => x.Key).ToList();
        var published = (await dbContext.ControlTemplates.AsNoTracking()
                .Where(x => keys.Contains(x.SourceKey))
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.SourceKey);
        var pending = definitions.Where(d => !IsCurrent(published.GetValueOrDefault(d.Key), d)).ToList();
        var skipped = definitions.Count - pending.Count;
        if (pending.Count == 0)
        {
            return new LockedPublishResult(0, 0, 0, skipped);
        }

        await using var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var languages = await LanguagesAsync(sdk, ct).ConfigureAwait(false);
        int created = 0, updated = 0, revived = 0;
        foreach (var definition in pending)
        {
            switch (await PublishOneAsync(sdk, languages, definition, published.GetValueOrDefault(definition.Key), ct)
                        .ConfigureAwait(false))
            {
                case Outcome.Created: created++; break;
                case Outcome.Updated: updated++; break;
                case Outcome.Revived: revived++; break;
                default: skipped++; break;
            }
        }

        return new LockedPublishResult(created, updated, revived, skipped);
    }

    private static bool IsCurrent(ControlTemplate? row, LockedTemplateDefinition definition) =>
        row != null && row.WorkflowState != Removed && row.CheckListId != 0 && row.SourceVersion >= definition.Version;

    private async Task<Outcome> PublishOneAsync(MicrotingDbContext sdk, Languages languages,
        LockedTemplateDefinition definition, ControlTemplate? known, CancellationToken ct)
    {
        ControlTemplate row;
        if (known == null)
        {
            row = new ControlTemplate
            {
                SourceKey = definition.Key, CheckListId = 0, Type = definition.Type, IsLocked = true,
                PublishClaimedAt = DateTime.UtcNow
            };
            if (!await TryCreateAsync(row).ConfigureAwait(false))
            {
                return Outcome.Skipped; // another pod inserted it first
            }
        }
        else
        {
            if (!await ClaimAsync(known.Id, ct).ConfigureAwait(false))
            {
                return Outcome.Skipped; // another pod holds the claim
            }

            row = await dbContext.ControlTemplates.SingleAsync(x => x.Id == known.Id, ct).ConfigureAwait(false);
            if (IsCurrent(row, definition))
            {
                await ReleaseClaimAsync(row.Id).ConfigureAwait(false); // finished by another pod meanwhile
                return Outcome.Skipped;
            }
        }

        try
        {
            return await CompleteAsync(sdk, languages, definition, row, ct).ConfigureAwait(false);
        }
        catch
        {
            // The next run starts over at once; every step it repeats writes only what differs.
            await ReleaseClaimAsync(row.Id).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Brings a claimed row, its form and its fields to the shipped version. <c>SourceVersion</c> is written only when
    /// every language of every due text has its translation; otherwise the row stays behind (claim released) and the
    /// next run retries: the texts due are worked out against the last completed version, not against the stored
    /// Danish text, so nothing is forgotten when a run stops or the translator fails.
    /// </summary>
    private async Task<Outcome> CompleteAsync(MicrotingDbContext sdk, Languages languages,
        LockedTemplateDefinition definition, ControlTemplate row, CancellationToken ct)
    {
        var outcome = row.WorkflowState == Removed ? Outcome.Revived
            : row.CheckListId == 0 || row.SourceVersion == null ? Outcome.Created
            : Outcome.Updated;
        var completedAt = await CompletedAtAsync(row, ct).ConfigureAwait(false);
        var folderId = await EnsureFoldersAsync(definition.FolderPath, ct).ConfigureAwait(false);

        // The form: created for a row left at 0, else revived when removed and its texts brought up to date.
        if (row.CheckListId == 0)
        {
            row.CheckListId = await formWriter.CreateFormAsync(sdk,
                new ComplianceFormSpec(FormTexts(definition, languages)), true, ct).ConfigureAwait(false);
            await row.Update(dbContext).ConfigureAwait(false);
        }
        else
        {
            await ReviveFormAsync(sdk, row.CheckListId, ct).ConfigureAwait(false);
            var pageId = await ComplianceFormWriter.PageIdAsync(sdk, row.CheckListId, ct).ConfigureAwait(false);
            foreach (var text in FormTexts(definition, languages))
            {
                await ComplianceTemplateService.WriteFormTextAsync(sdk, row.CheckListId, pageId, text, ct)
                    .ConfigureAwait(false);
            }
        }

        var fieldIds = await SyncFieldsAsync(sdk, languages, definition, row, ct).ConfigureAwait(false);

        if (row.Type != definition.Type)
        {
            // An existing template never changes type: it may sit in a control set that still rolls it out.
            Console.WriteLine($"LockedTemplatePublisher: warning: {definition.Key} ships as {definition.Type} but is "
                              + $"stored as {row.Type}; the stored type is kept");
        }

        if (row.WorkflowState == Removed || row.ControlFolderId != folderId || !row.IsLocked)
        {
            row.WorkflowState = Created;
            row.ControlFolderId = folderId;
            row.IsLocked = true;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        if (definition.En != null && languages.English is { } english)
        {
            await MarkAsync(row.Id, ControlTextKind.TemplateName, row.CheckListId, english, ct).ConfigureAwait(false);
            await MarkAsync(row.Id, ControlTextKind.TemplateDescription, row.CheckListId, english, ct)
                .ConfigureAwait(false);
        }

        var due = completedAt is { } since
            ? await DanishWrittenSinceAsync(sdk, languages.Danish, row.CheckListId, fieldIds, since, ct)
                .ConfigureAwait(false)
            : null;
        var translation = await translationFiller.FillAsync(sdk, dbContext, row.Id, due, ct).ConfigureAwait(false);
        if (translation.Untranslated > 0)
        {
            Console.WriteLine($"LockedTemplatePublisher: {definition.Key} v{definition.Version} left pending: "
                              + $"{translation.Untranslated} text(s) not translated; the next run retries");
            await ReleaseClaimAsync(row.Id).ConfigureAwait(false);
            return Outcome.Skipped;
        }

        row.SourceVersion = definition.Version;
        row.PublishClaimedAt = null;
        await row.Update(dbContext).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>
    /// When the row's current <c>SourceVersion</c> was completed: the first version row that carries it (the final
    /// update of that run). Null when no version was ever completed, so every text is due.
    /// </summary>
    private async Task<DateTime?> CompletedAtAsync(ControlTemplate row, CancellationToken ct) =>
        row.SourceVersion is not { } completed
            ? null
            : await dbContext.ControlTemplateVersions.AsNoTracking()
                .Where(x => x.ControlTemplateId == row.Id && x.SourceVersion == completed)
                .MinAsync(x => (DateTime?)x.UpdatedAt, ct).ConfigureAwait(false);

    /// <summary>
    /// The texts whose Danish row was written after <paramref name="since"/>: by this run or by a run that did not
    /// complete. Only the publisher writes the Danish texts of a locked form, and only when they differ, so these
    /// are the texts that changed since the last completed version. The SDK stores whole seconds, so a text written
    /// in the second of the completion counts as due: at worst it is translated once more, never forgotten.
    /// </summary>
    private static async Task<HashSet<(ControlTextKind Kind, int SubjectId)>> DanishWrittenSinceAsync(
        MicrotingDbContext sdk, int danishId, int formId, IReadOnlyCollection<int> fieldIds, DateTime completedAt,
        CancellationToken ct)
    {
        var since = completedAt.AddTicks(-(completedAt.Ticks % TimeSpan.TicksPerSecond));
        var due = new HashSet<(ControlTextKind Kind, int SubjectId)>();
        if (await sdk.CheckListTranslations.AsNoTracking().AnyAsync(x =>
                x.CheckListId == formId && x.LanguageId == danishId && x.WorkflowState != Removed &&
                x.UpdatedAt >= since, ct).ConfigureAwait(false))
        {
            due.Add((ControlTextKind.TemplateName, formId));
            due.Add((ControlTextKind.TemplateDescription, formId));
        }

        foreach (var fieldId in await sdk.FieldTranslations.AsNoTracking()
                     .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId &&
                                 x.WorkflowState != Removed && x.UpdatedAt >= since)
                     .Select(x => x.FieldId).Distinct().ToListAsync(ct).ConfigureAwait(false))
        {
            due.Add((ControlTextKind.FieldLabel, fieldId));
            due.Add((ControlTextKind.FieldDescription, fieldId));
        }

        var optionIds = sdk.FieldOptions.Where(x => fieldIds.Contains(x.FieldId)).Select(x => x.Id);
        foreach (var optionId in await sdk.FieldOptionTranslations.AsNoTracking()
                     .Where(x => optionIds.Contains(x.FieldOptionId) && x.LanguageId == danishId &&
                                 x.WorkflowState != Removed && x.UpdatedAt >= since)
                     .Select(x => x.FieldOptionId).Distinct().ToListAsync(ct).ConfigureAwait(false))
        {
            due.Add((ControlTextKind.OptionText, optionId));
        }

        return due;
    }

    /// <summary>
    /// The shipped fields by key, in the shipped order, one at a time. A new key's row is written first, pending
    /// (<c>FieldId = 0</c>), then its SDK field is created and the id filled in. A pending row left by a run that
    /// stopped adopts the field that run created (same page, same position and type, no key row) before a new one
    /// is created, so a key never gets a second field. Returns the shipped fields' ids.
    /// </summary>
    private async Task<IReadOnlyList<int>> SyncFieldsAsync(MicrotingDbContext sdk, Languages languages,
        LockedTemplateDefinition definition, ControlTemplate row, CancellationToken ct)
    {
        var allKeyRows = await dbContext.ControlTemplateFields
            .Where(x => x.ControlTemplateId == row.Id)
            .OrderBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var keyRows = allKeyRows.Where(x => x.WorkflowState != Removed)
            .GroupBy(x => x.FieldKey)
            .ToDictionary(g => g.Key, g => g.First());
        var keyed = allKeyRows.Where(x => x.FieldId != 0).Select(x => x.FieldId).ToHashSet();
        var typeNames = await sdk.FieldTypes.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Type, ct)
            .ConfigureAwait(false);
        var knownTypes = await sdk.Fields.AsNoTracking()
            .Where(x => keyed.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.FieldTypeId is { } id ? typeNames.GetValueOrDefault(id) : null, ct)
            .ConfigureAwait(false);
        var pageId = await ComplianceFormWriter.PageIdAsync(sdk, row.CheckListId, ct).ConfigureAwait(false);

        var shippedIds = new List<int>();
        for (var index = 0; index < definition.Fields.Count; index++)
        {
            var field = definition.Fields[index];
            keyRows.TryGetValue(field.Key, out var keyRow);
            if (keyRow != null && knownTypes.GetValueOrDefault(keyRow.FieldId) is { } storedType &&
                storedType != field.FieldType)
            {
                throw new InvalidOperationException(
                    $"Locked template {definition.Key}: field {field.Key} is {storedType}; a key never changes type");
            }

            if (keyRow == null)
            {
                keyRow = new ControlTemplateField { ControlTemplateId = row.Id, FieldId = 0, FieldKey = field.Key };
                await keyRow.Create(dbContext).ConfigureAwait(false);
            }

            var existingId = keyRow.FieldId != 0
                ? keyRow.FieldId
                : await AdoptableFieldAsync(sdk, pageId, index, field.FieldType, typeNames, keyed, ct)
                    .ConfigureAwait(false);
            var fieldId = (await formWriter.UpsertFieldsAsync(sdk, row.CheckListId,
                [ToSpec(field, existingId, index, languages)], ct).ConfigureAwait(false))[field.Key];
            keyed.Add(fieldId);
            shippedIds.Add(fieldId);
            if (keyRow.FieldId != fieldId || keyRow.RetiredInVersion != null)
            {
                keyRow.FieldId = fieldId;
                keyRow.RetiredInVersion = null; // shipped again
                await keyRow.Update(dbContext).ConfigureAwait(false);
            }

            await formWriter.ReplaceRulesAsync(dbContext, fieldId, field.Rules, ct).ConfigureAwait(false);

            if (languages.English is { } english)
            {
                if (field.En != null)
                {
                    await MarkAsync(row.Id, ControlTextKind.FieldLabel, fieldId, english, ct).ConfigureAwait(false);
                    await MarkAsync(row.Id, ControlTextKind.FieldDescription, fieldId, english, ct)
                        .ConfigureAwait(false);
                }

                var optionIds = (await sdk.FieldOptions.AsNoTracking()
                        .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
                        .OrderBy(x => x.Id)
                        .Select(x => new { x.Key, x.Id })
                        .ToListAsync(ct).ConfigureAwait(false))
                    .GroupBy(x => x.Key)
                    .ToDictionary(g => g.Key, g => g.First().Id);
                foreach (var option in OptionsOf(field).Where(x => x.En != null))
                {
                    await MarkAsync(row.Id, ControlTextKind.OptionText, optionIds[option.Key], english, ct)
                        .ConfigureAwait(false);
                }
            }
        }

        // A dropped key is retired; its field stays on the form as it is (see the spec's "Retiring a field").
        var shipped = definition.Fields.Select(x => x.Key).ToHashSet();
        foreach (var dropped in keyRows.Values.Where(x => !shipped.Contains(x.FieldKey) && x.RetiredInVersion == null))
        {
            dropped.RetiredInVersion = definition.Version;
            await dropped.Update(dbContext).ConfigureAwait(false);
        }

        return shippedIds;
    }

    /// <summary>
    /// The field a stopped run created for a pending key: a live field on the page at the key's position, of its
    /// type, that no key row of the template refers to. Null when there is none (the run stopped before creating it).
    /// </summary>
    private static async Task<int?> AdoptableFieldAsync(MicrotingDbContext sdk, int pageId, int index, string fieldType,
        IReadOnlyDictionary<int, string> typeNames, IReadOnlySet<int> keyed, CancellationToken ct)
    {
        var typeIds = typeNames.Where(x => x.Value == fieldType).Select(x => x.Key).ToList();
        return (await sdk.Fields.AsNoTracking()
                .Where(x => x.CheckListId == pageId && x.ParentFieldId == null && x.WorkflowState != Removed &&
                            x.DisplayIndex == index && x.FieldTypeId != null && typeIds.Contains(x.FieldTypeId.Value))
                .OrderBy(x => x.Id)
                .Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(id => !keyed.Contains(id))
            .Select(id => (int?)id)
            .FirstOrDefault();
    }

    private static IReadOnlyList<LockedOption> OptionsOf(LockedFieldDefinition field) =>
        ComplianceTemplateValidator.HasOptions(field.FieldType) ? field.Options : [];

    private static ComplianceFieldSpec ToSpec(LockedFieldDefinition field, int? fieldId, int index, Languages languages)
    {
        List<ComplianceFieldTextModel> texts =
            [new() { LanguageId = languages.Danish, Label = field.Da.Label, Description = field.Da.Description }];
        if (field.En != null && languages.English is { } english)
        {
            texts.Add(new ComplianceFieldTextModel
                { LanguageId = english, Label = field.En.Label, Description = field.En.Description });
        }

        var options = OptionsOf(field).Select((option, order) =>
        {
            List<ComplianceOptionTextModel> optionTexts = [new() { LanguageId = languages.Danish, Text = option.Da }];
            if (option.En != null && languages.English is { } en)
            {
                optionTexts.Add(new ComplianceOptionTextModel { LanguageId = en, Text = option.En });
            }

            return new ComplianceOptionSpec(option.Key, order, optionTexts);
        }).ToList();
        return new ComplianceFieldSpec(fieldId, field.Key, field.FieldType, field.Required, index, texts, options,
            field.UnitName, field.MinValue, field.MaxValue, field.DecimalCount, field.FrequencyUnit,
            field.FrequencyEvery);
    }

    private static List<ComplianceTextModel> FormTexts(LockedTemplateDefinition definition, Languages languages)
    {
        List<ComplianceTextModel> texts =
            [new() { LanguageId = languages.Danish, Name = definition.Da.Name, Description = definition.Da.Description }];
        if (definition.En != null && languages.English is { } english)
        {
            texts.Add(new ComplianceTextModel
                { LanguageId = english, Name = definition.En.Name, Description = definition.En.Description });
        }

        return texts;
    }

    private static async Task<Languages> LanguagesAsync(MicrotingDbContext sdk, CancellationToken ct)
    {
        var languages = await sdk.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == DanishCode || x.LanguageCode == EnglishCode)
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.LanguageCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var danish = languages.FirstOrDefault(x => x.LanguageCode == DanishCode)?.Id
                     ?? throw new InvalidOperationException("The SDK has no Danish language");
        return new Languages(danish, languages.FirstOrDefault(x => x.LanguageCode == EnglishCode)?.Id);
    }

    /// <summary>
    /// The folder path, matched by SourceKey; a missing folder is created (with the shipped sort order), a renamed or
    /// moved one updated. An existing folder's sort order is left as it is.
    /// </summary>
    private async Task<int?> EnsureFoldersAsync(IReadOnlyList<LockedFolderRef> path, CancellationToken ct)
    {
        int? parentId = null;
        foreach (var wanted in path)
        {
            var folder = await dbContext.ControlFolders.FirstOrDefaultAsync(x => x.SourceKey == wanted.Key, ct)
                .ConfigureAwait(false);
            if (folder == null)
            {
                folder = new ControlFolder
                {
                    Name = wanted.Name, ParentId = parentId, SortOrder = wanted.SortOrder ?? 0, IsLocked = true,
                    SourceKey = wanted.Key
                };
                if (!await TryCreateAsync(folder).ConfigureAwait(false))
                {
                    folder = await dbContext.ControlFolders.SingleAsync(x => x.SourceKey == wanted.Key, ct)
                        .ConfigureAwait(false);
                }
            }

            if (folder.Name != wanted.Name || folder.ParentId != parentId || !folder.IsLocked ||
                folder.WorkflowState == Removed)
            {
                folder.Name = wanted.Name;
                folder.ParentId = parentId;
                folder.IsLocked = true;
                folder.WorkflowState = Created;
                await folder.Update(dbContext).ConfigureAwait(false);
            }

            parentId = folder.Id;
        }

        return parentId;
    }

    /// <summary>Inserts the row; false when another pod inserted the same SourceKey first.</summary>
    private async Task<bool> TryCreateAsync(PnBase entity)
    {
        try
        {
            await entity.Create(dbContext).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException
                                          { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            dbContext.Entry(entity).State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>One UPDATE; true only for the pod whose UPDATE changed the row.</summary>
    private async Task<bool> ClaimAsync(int id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var staleBefore = now - ClaimTimeout;
        return await dbContext.ControlTemplates
            .Where(x => x.Id == id && (x.PublishClaimedAt == null || x.PublishClaimedAt < staleBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, now), ct)
            .ConfigureAwait(false) == 1;
    }

    private async Task ReleaseClaimAsync(int id)
    {
        try
        {
            await dbContext.ControlTemplates.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, (DateTime?)null))
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Console.WriteLine($"LockedTemplatePublisher: releasing the claim of template {id} failed: {e.Message}");
        }
    }

    /// <summary>The parent form and its page, live again when the template is revived.</summary>
    private static async Task ReviveFormAsync(MicrotingDbContext sdk, int formId, CancellationToken ct)
    {
        var removed = await sdk.CheckLists
            .Where(x => (x.Id == formId || x.ParentId == formId) && x.WorkflowState == Removed)
            .OrderBy(x => x.ParentId != null)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var checkList in removed)
        {
            checkList.WorkflowState = Created;
            await checkList.Update(sdk).ConfigureAwait(false);
        }
    }

    private Task MarkAsync(int templateId, ControlTextKind kind, int subjectId, int languageId, CancellationToken ct) =>
        ComplianceTemplateService.MarkEditedAsync(dbContext, templateId, kind, subjectId, languageId, ct);
}

/// <summary>What one publish run did, per template shipped.</summary>
public sealed record LockedPublishResult(int Created, int Updated, int Revived, int Skipped);
