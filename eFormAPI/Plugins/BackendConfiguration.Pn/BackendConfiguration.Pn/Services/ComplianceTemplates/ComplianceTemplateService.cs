#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using CheckListTranslation = Microting.eForm.Infrastructure.Data.Entities.CheckListTranslation;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using SdkField = Microting.eForm.Infrastructure.Data.Entities.Field;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
/// <remarks>
/// SDK rows are written through <see cref="IComplianceFormWriter"/> (entity Create/Update, so versions are written).
/// The two databases have no shared transaction; every multi-step write keeps the template out of every list until
/// it is complete (CheckListId stays 0 while a template or copy is being created).
/// </remarks>
public sealed class ComplianceTemplateService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IComplianceFormWriter formWriter,
    ITemplateTranslationFiller translationFiller,
    ComplianceOwnPoints.IOwnPointsTemplateHook? ownPoints = null,
    IWorkerTagMembershipService? workerTags = null) : IComplianceTemplateService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string DanishCode = "da";

    public List<string> GetFieldTypes() => ComplianceTemplateValidator.OfferedFieldTypes.ToList();

    // ------------------------------------------------------------------ reading

    public async Task<OperationDataResult<List<ComplianceTemplateListItemModel>>> ListAsync(
        ComplianceTemplateListRequest request, CancellationToken ct = default)
    {
        var query = dbContext.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.CheckListId != 0);
        if (ownPoints != null)
        {
            // A property's own points are hidden templates: never in "Skabeloner".
            query = query.Where(x => !dbContext.ControlOwnPointForms.Any(f =>
                f.ControlTemplateId == x.Id && f.WorkflowState != Removed));
        }

        if (request.Type is { } type)
        {
            query = query.Where(x => x.Type == type);
        }

        var folders = await dbContext.ControlFolders.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name, x.ParentId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (request.FolderId is { } folderId)
        {
            var inFolder = ComplianceFolderService.DescendantsOf(folderId, folders.ToDictionary(x => x.Id, x => x.ParentId))
                .Append(folderId).ToList();

            query = query.Where(x => x.ControlFolderId != null && inFolder.Contains(x.ControlFolderId.Value));
        }
        else if (request.WithoutFolder)
        {
            // A template whose folder is not live has no place in the tree either: it is "Uden mappe" too.
            var liveFolderIds = folders.Select(x => x.Id).ToList();
            query = query.Where(x => x.ControlFolderId == null || !liveFolderIds.Contains(x.ControlFolderId.Value));
        }

        var rows = await query.OrderBy(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return new OperationDataResult<List<ComplianceTemplateListItemModel>>(true, []);
        }

        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var danishId = await DanishIdAsync(sdk, ct).ConfigureAwait(false);
        var formIds = rows.Select(x => x.CheckListId).ToList();
        var names = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => formIds.Contains(x.CheckListId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.CheckListId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.CheckListId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? string.Empty);

        var pages = await sdk.CheckLists.AsNoTracking()
            .Where(x => x.ParentId != null && formIds.Contains(x.ParentId.Value) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, ParentId = x.ParentId!.Value })
            .ToListAsync(ct).ConfigureAwait(false);
        var pageIds = pages.Select(x => x.Id).ToList();
        var fields = await sdk.Fields.AsNoTracking()
            .Where(x => x.CheckListId != null && pageIds.Contains(x.CheckListId.Value) && x.ParentFieldId == null &&
                        x.WorkflowState != Removed)
            .Select(x => new { x.Id, PageId = x.CheckListId!.Value, x.DisplayIndex })
            .ToListAsync(ct).ConfigureAwait(false);
        var fieldsByForm = fields
            .Join(pages, f => f.PageId, p => p.Id, (f, p) => new { p.ParentId, f.Id, f.DisplayIndex })
            .GroupBy(x => x.ParentId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id).Select(x => x.Id).ToList());

        // Every label when searching (the points are searched), else the first two of each form for the list.
        var search = request.Search?.Trim();
        var fieldIds = string.IsNullOrEmpty(search)
            ? fieldsByForm.Values.SelectMany(x => x.Take(2)).ToList()
            : fields.Select(x => x.Id).ToList();
        var labels = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.FieldId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.FieldId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? string.Empty);

        if (!string.IsNullOrEmpty(search))
        {
            // "Søg" finds a template by its Danish name or by one of its points (the Danish field labels).
            bool Matches(string text) => text.Contains(search, StringComparison.OrdinalIgnoreCase);
            rows = rows.Where(x => Matches(names.GetValueOrDefault(x.CheckListId, string.Empty)) ||
                                   fieldsByForm.GetValueOrDefault(x.CheckListId, [])
                                       .Any(id => Matches(labels.GetValueOrDefault(id, string.Empty))))
                .ToList();
        }

        var usage = await ControlTemplateUsage.PropertiesAsync(dbContext, rows.Select(x => x.Id).ToList(), ct)
            .ConfigureAwait(false);
        var folderNames = folders.ToDictionary(x => x.Id, x => x.Name);
        var items = rows.Select(row =>
            {
                var formFields = fieldsByForm.GetValueOrDefault(row.CheckListId, []);
                var used = usage.GetValueOrDefault(row.Id) ?? [];
                return new ComplianceTemplateListItemModel
                {
                    Id = row.Id,
                    Type = row.Type,
                    Name = names.GetValueOrDefault(row.CheckListId, string.Empty),
                    FirstFieldLabels = formFields.Take(2).Select(id => labels.GetValueOrDefault(id, string.Empty))
                        .ToList(),
                    FolderId = row.ControlFolderId,
                    FolderName = row.ControlFolderId is { } id ? folderNames.GetValueOrDefault(id) : null,
                    FieldCount = formFields.Count,
                    IsLocked = row.IsLocked,
                    PropertyCount = used.Count,
                    OwnPointsPropertyCount = used.Count(x => x.HasOwnPoints)
                };
            })
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id)
            .ToList();
        return new OperationDataResult<List<ComplianceTemplateListItemModel>>(true, items);
    }

    public async Task<OperationDataResult<ComplianceTemplateModel>> GetAsync(int id, CancellationToken ct = default)
    {
        var row = await LiveTemplateAsync(id, ct).ConfigureAwait(false);
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var stored = await LoadAsync(sdk, row, ct).ConfigureAwait(false);
        if (await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            stored.Model.TypeLocked = await ControlTemplateTypeLock.IsLockedAsync(dbContext, row.Id, ct)
                .ConfigureAwait(false);
        }

        return new OperationDataResult<ComplianceTemplateModel>(true, stored.Model);
    }

    public async Task<OperationDataResult<List<CompliancePreviewFieldModel>>> PreviewAsync(int id, int languageId,
        CancellationToken ct = default)
    {
        var row = await LiveTemplateAsync(id, ct).ConfigureAwait(false);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var language = await sdk.Languages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == languageId, ct)
                           .ConfigureAwait(false)
                       ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.LanguageNotFound);
        var form = await core.ReadeForm(row.CheckListId, language).ConfigureAwait(false);
        var pageIds = await sdk.CheckLists.AsNoTracking()
            .Where(x => x.ParentId == row.CheckListId)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var sdkFields = await sdk.Fields.AsNoTracking()
            .Where(x => x.CheckListId != null && pageIds.Contains(x.CheckListId.Value))
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        return new OperationDataResult<List<CompliancePreviewFieldModel>>(true,
            ComplianceTemplatePreviewMapper.Map(form, sdkFields));
    }

    // ------------------------------------------------------------------ writing

    public async Task<OperationDataResult<int>> CreateAsync(ComplianceTemplateCreateModel model,
        CancellationToken ct = default)
    {
        await RequireCreatableTypeAsync(model.Type, ct).ConfigureAwait(false);
        if (!ComplianceTemplateValidator.IsValidName(model.Name))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.TemplateNameInvalid);
        }

        await ComplianceFolderService.RequireUnlockedFolderAsync(dbContext, model.FolderId, ct).ConfigureAwait(false);
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var danishId = await DanishIdAsync(sdk, ct).ConfigureAwait(false);

        var row = new ControlTemplate { CheckListId = 0, Type = model.Type, ControlFolderId = model.FolderId };
        await row.Create(dbContext).ConfigureAwait(false);
        var formId = await formWriter.CreateFormAsync(sdk,
            new ComplianceFormSpec([new ComplianceTextModel { LanguageId = danishId, Name = model.Name.Trim() }]),
            false, ct).ConfigureAwait(false);
        row.CheckListId = formId;
        await row.Update(dbContext).ConfigureAwait(false);

        await translationFiller.FillAsync(sdk, dbContext, row.Id, null, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, row.Id);
    }

    /// <remarks>
    /// A template behind a live control (a link that is not closed) is not saved: 409, and the editor saves a draft
    /// instead (<see cref="ComplianceControlSets.IComplianceTemplateDraftService"/>), so workers never see half an edit.
    /// </remarks>
    public async Task<OperationResult> UpdateAsync(int id, ComplianceTemplateModel model, CancellationToken ct = default)
    {
        var row = await UnlockedTemplateAsync(id, ct).ConfigureAwait(false);
        if (await ControlTemplateUsage.HasLiveLinkAsync(dbContext, row.Id, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceControlSetErrors.TemplateHasLiveLink);
        }

        if (ownPoints == null)
        {
            return await SaveAsync(row, model, ct).ConfigureAwait(false);
        }

        await ownPoints.ValidateFieldsAsync(row.Id, model.Fields, ct).ConfigureAwait(false);
        var saved = await SaveAsync(row, model, ct).ConfigureAwait(false);
        var failure = await ownPoints.TemplateSavedAsync(row.Id, model.Fields.Count, ct).ConfigureAwait(false);
        return failure == null ? saved : new OperationResult(false, failure);
    }

    /// <summary>
    /// Part 2's save path without the live-control check: publishing a draft writes the template's form whatever
    /// controls use it.
    /// </summary>
    internal async Task<OperationResult> SaveFormAsync(int id, ComplianceTemplateModel model, CancellationToken ct) =>
        await SaveAsync(await UnlockedTemplateAsync(id, ct).ConfigureAwait(false), model, ct).ConfigureAwait(false);

    private async Task<ControlTemplate> UnlockedTemplateAsync(int id, CancellationToken ct)
    {
        var row = await LiveTemplateAsync(id, ct).ConfigureAwait(false);
        return row.IsLocked ? throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.TemplateLocked) : row;
    }

    private async Task<OperationResult> SaveAsync(ControlTemplate row, ComplianceTemplateModel model,
        CancellationToken ct)
    {
        // A type change: the target must be creatable (with the logbook switch off only a scheduled control, as
        // before), and the type of a template in use never changes (Q-S2).
        if (model.Type != row.Type)
        {
            await RequireCreatableTypeAsync(model.Type, ct).ConfigureAwait(false);
            if (await ControlTemplateTypeLock.IsLockedAsync(dbContext, row.Id, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.TemplateTypeLocked);
            }
        }

        // The validator then refuses a field that does not fit the type (a SendReminder rule on a Logbook).
        if (model.Type == ControlTemplateType.Logbook)
        {
            ComplianceTemplateValidator.ClearFrequencies(model.Fields);
        }

        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var danishId = await DanishIdAsync(sdk, ct).ConfigureAwait(false);
        foreach (var field in model.Fields)
        {
            Complete(field, danishId);
        }

        var errors = ComplianceTemplateValidator.Validate(model, danishId);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        await RequireLiveGroupsAsync(model, ct).ConfigureAwait(false);

        if (model.FolderId != row.ControlFolderId)
        {
            await ComplianceFolderService.RequireUnlockedFolderAsync(dbContext, model.FolderId, ct).ConfigureAwait(false);
        }

        var stored = await LoadAsync(sdk, row, ct).ConfigureAwait(false);
        var storedFields = stored.Model.Fields.ToDictionary(x => x.FieldId!.Value);
        if (model.Fields.Any(x => x.FieldId is { } fieldId && !storedFields.ContainsKey(fieldId)))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FieldNotFound);
        }

        // A field's type never changes under its key: stored answers would be read as the other type. To change
        // the type, the field is removed and a new one added.
        if (model.Fields.Any(x => x.FieldId is { } fieldId && storedFields[fieldId].FieldType != x.FieldType))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FieldTypeChanged);
        }

        var texts = new TextDiff(stored.Texts, danishId);

        // The template's name and description, on the form and on its page.
        foreach (var text in model.Texts)
        {
            var name = texts.Visit(ControlTextKind.TemplateName, row.CheckListId, text.LanguageId, text.Name);
            var description = texts.Visit(ControlTextKind.TemplateDescription, row.CheckListId, text.LanguageId,
                text.Description);
            if (name || description)
            {
                await WriteFormTextAsync(sdk, row.CheckListId, stored.PageId, text, ct).ConfigureAwait(false);
            }
        }

        // The fields: stored keys kept, new fields get a fresh key.
        // A text in another language is written when it is not empty or replaces a stored one; an empty new one is
        // left to the translation filler.
        var specs = model.Fields.Select((field, index) => ToSpec(field, field.FieldId,
                field.FieldId is { } fieldId ? storedFields[fieldId].FieldKey ?? NewKey() : NewKey(), index,
                text => text.LanguageId == danishId || !string.IsNullOrEmpty(text.Label) ||
                        !string.IsNullOrEmpty(text.Description) || (field.FieldId is { } storedId &&
                            stored.Texts.ContainsKey((ControlTextKind.FieldLabel, storedId, text.LanguageId))),
                (option, text) => text.LanguageId == danishId || !string.IsNullOrEmpty(text.Text) ||
                                  (option.FieldOptionId is { } optionId &&
                                   stored.Texts.ContainsKey((ControlTextKind.OptionText, optionId, text.LanguageId)))))
            .ToList();
        var fieldIds = await formWriter.UpsertFieldsAsync(sdk, row.CheckListId, specs, ct).ConfigureAwait(false);
        foreach (var spec in specs.Where(x => x.FieldId is not { } storedId || storedFields[storedId].FieldKey == null))
        {
            await new ControlTemplateField
            {
                ControlTemplateId = row.Id, FieldId = fieldIds[spec.FieldKey], FieldKey = spec.FieldKey
            }.Create(dbContext).ConfigureAwait(false);
        }

        for (var i = 0; i < model.Fields.Count; i++)
        {
            var field = model.Fields[i];
            var fieldId = fieldIds[specs[i].FieldKey];
            await formWriter.ReplaceRulesAsync(dbContext, fieldId, field.Rules, ct).ConfigureAwait(false);
            if (field.FieldId is { } storedId)
            {
                await RemoveOptionsAsync(sdk, storedId,
                    ComplianceTemplateValidator.HasOptions(field.FieldType)
                        ? field.Options.Select(x => x.Key!).ToHashSet()
                        : [], ct).ConfigureAwait(false);
            }
        }

        // Fields removed in the editor are soft-deleted, as the host's editor does, with their key and rules.
        var kept = model.Fields.Where(x => x.FieldId != null).Select(x => x.FieldId!.Value).ToHashSet();
        foreach (var removed in storedFields.Keys.Where(x => !kept.Contains(x)))
        {
            await RemoveFieldAsync(sdk, row.Id, removed, ct).ConfigureAwait(false);
        }

        // Texts of fields and options, now that every subject has an id.
        var optionIds = await OptionIdsAsync(sdk, fieldIds.Values.ToList(), ct).ConfigureAwait(false);
        for (var i = 0; i < model.Fields.Count; i++)
        {
            var field = model.Fields[i];
            var fieldId = fieldIds[specs[i].FieldKey];
            foreach (var text in field.Texts)
            {
                texts.Visit(ControlTextKind.FieldLabel, fieldId, text.LanguageId, text.Label);
                texts.Visit(ControlTextKind.FieldDescription, fieldId, text.LanguageId, text.Description);
            }

            if (!ComplianceTemplateValidator.HasOptions(field.FieldType))
            {
                continue;
            }

            foreach (var option in field.Options)
            {
                var optionId = optionIds[(fieldId, option.Key!)];
                foreach (var text in option.Texts)
                {
                    texts.Visit(ControlTextKind.OptionText, optionId, text.LanguageId, text.Text);
                }
            }
        }

        foreach (var (kind, subjectId, languageId) in texts.EditedTranslations)
        {
            await MarkEditedAsync(row.Id, kind, subjectId, languageId, ct).ConfigureAwait(false);
        }

        if (row.ControlFolderId != model.FolderId || row.Type != model.Type)
        {
            row.ControlFolderId = model.FolderId;
            row.Type = model.Type;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        await translationFiller.FillAsync(sdk, dbContext, row.Id, texts.ChangedDanish, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationDataResult<int>> CopyAsync(int id, ComplianceTemplateCopyModel model,
        CancellationToken ct = default)
    {
        var source = await LiveTemplateAsync(id, ct).ConfigureAwait(false);
        await RequireOwnTaskNotLiveAsync(source.Id, ct).ConfigureAwait(false);
        await ComplianceFolderService.RequireUnlockedFolderAsync(dbContext, model.FolderId, ct).ConfigureAwait(false);
        var type = model.TargetType ?? source.Type;
        if (type != source.Type)
        {
            await RequireCreatableTypeAsync(type, ct).ConfigureAwait(false);
        }

        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var stored = await LoadAsync(sdk, source, ct).ConfigureAwait(false);

        // A retired field is no longer part of the source's current version, so the copy leaves it out.
        var fields = stored.Model.Fields.Where(x => !x.Retired).ToList();

        // "Kopiér som Logbog": no frequency, and every field must fit, before anything is written.
        if (type == ControlTemplateType.Logbook && source.Type != ControlTemplateType.Logbook)
        {
            ComplianceTemplateValidator.ClearFrequencies(fields);
            if (!fields.All(x => ComplianceTemplateValidator.FitsType(type, x)))
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FieldsDoNotFit);
            }
        }

        var copy = new ControlTemplate
        {
            CheckListId = 0, Type = type, ControlFolderId = model.FolderId, SourceTemplateId = source.Id
        };
        await copy.Create(dbContext).ConfigureAwait(false);
        var formId = await formWriter.CreateFormAsync(sdk, new ComplianceFormSpec(stored.Model.Texts), false, ct)
            .ConfigureAwait(false);

        var specs = fields.Select((field, index) => ToSpec(field, null, NewKey(), index, _ => true, (_, _) => true))
            .ToList();
        var fieldIds = await formWriter.UpsertFieldsAsync(sdk, formId, specs, ct).ConfigureAwait(false);

        var newFieldIdOf = new Dictionary<int, int>();
        for (var i = 0; i < fields.Count; i++)
        {
            var newFieldId = fieldIds[specs[i].FieldKey];
            newFieldIdOf[fields[i].FieldId!.Value] = newFieldId;
            await new ControlTemplateField
            {
                ControlTemplateId = copy.Id, FieldId = newFieldId, FieldKey = specs[i].FieldKey,
                SourceFieldKey = fields[i].FieldKey
            }.Create(dbContext).ConfigureAwait(false);
            await formWriter.ReplaceRulesAsync(dbContext, newFieldId, fields[i].Rules, ct).ConfigureAwait(false);
        }

        // Translations edited by hand in the source stay edited by hand in the copy.
        var newOptionIds = await OptionIdsAsync(sdk, newFieldIdOf.Values.ToList(), ct).ConfigureAwait(false);
        var newOptionIdOf = fields
            .SelectMany(f => f.Options.Select(o => (Old: o.FieldOptionId!.Value,
                New: newOptionIds[(newFieldIdOf[f.FieldId!.Value], o.Key!)])))
            .ToDictionary(x => x.Old, x => x.New);
        var markers = await dbContext.ControlTranslationEdits.AsNoTracking()
            .Where(x => x.ControlTemplateId == source.Id && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var marker in markers)
        {
            int? subjectId = marker.TextKind switch
            {
                ControlTextKind.TemplateName or ControlTextKind.TemplateDescription => formId,
                ControlTextKind.FieldLabel or ControlTextKind.FieldDescription =>
                    newFieldIdOf.TryGetValue(marker.SubjectId, out var f) ? f : null,
                _ => newOptionIdOf.TryGetValue(marker.SubjectId, out var o) ? o : null
            };
            if (subjectId != null)
            {
                await MarkEditedAsync(copy.Id, marker.TextKind, subjectId.Value, marker.LanguageId, ct)
                    .ConfigureAwait(false);
            }
        }

        copy.CheckListId = formId;
        await copy.Update(dbContext).ConfigureAwait(false);

        // The texts were copied as they are; only a language the source lacks is filled.
        await translationFiller.FillAsync(sdk, dbContext, copy.Id, new HashSet<(ControlTextKind, int)>(), ct)
            .ConfigureAwait(false);
        return new OperationDataResult<int>(true, copy.Id);
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        var row = await UnlockedTemplateAsync(id, ct).ConfigureAwait(false);
        // In a set, behind a live control, placed as a logbook or with logbook entries (SK16): the type lock's uses.
        if (await ControlTemplateTypeLock.IsLockedAsync(dbContext, row.Id, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceControlSetErrors.TemplateInUse);
        }

        await RequireOwnTaskNotLiveAsync(row.Id, ct).ConfigureAwait(false);
        await row.Delete(dbContext).ConfigureAwait(false);
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var pages = await sdk.CheckLists
            .Where(x => (x.Id == row.CheckListId || x.ParentId == row.CheckListId) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var page in pages.OrderByDescending(x => x.ParentId != null))
        {
            await page.Delete(sdk).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    /// <remarks>
    /// Only the folder changes, never the form, so a template behind a live control can be moved. Every template is
    /// checked before any is written: a missing one (or a property's own points, which "Skabeloner" never lists)
    /// 404, a locked one 409. A template already in the target is left as it is.
    /// </remarks>
    public async Task<OperationResult> MoveAsync(ComplianceTemplateMoveModel model, CancellationToken ct = default)
    {
        var ids = model.TemplateIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.TemplatesToMoveRequired);
        }

        await ComplianceFolderService.RequireUnlockedFolderAsync(dbContext, model.FolderId, ct).ConfigureAwait(false);
        var rows = await dbContext.ControlTemplates
            .Where(x => ids.Contains(x.Id) && x.WorkflowState != Removed && x.CheckListId != 0 &&
                        !dbContext.ControlOwnPointForms.Any(f => f.ControlTemplateId == x.Id && f.WorkflowState != Removed))
            .ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count != ids.Count)
        {
            throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.TemplateNotFound);
        }

        if (rows.Any(x => x.IsLocked))
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.TemplateLocked);
        }

        foreach (var row in rows.Where(x => x.ControlFolderId != model.FolderId))
        {
            row.ControlFolderId = model.FolderId;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    public async Task<OperationDataResult<List<ComplianceTemplateUsageModel>>> GetUsageAsync(int id,
        CancellationToken ct = default)
    {
        var row = await LiveTemplateAsync(id, ct).ConfigureAwait(false);
        var used = (await ControlTemplateUsage.PropertiesAsync(dbContext, [row.Id], ct).ConfigureAwait(false))
            .GetValueOrDefault(row.Id, []);
        var propertyIds = used.Select(x => x.PropertyId).ToList();
        var names = await dbContext.Properties.AsNoTracking()
            .Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? string.Empty, ct).ConfigureAwait(false);
        var items = used
            .Select(x => new ComplianceTemplateUsageModel
            {
                PropertyId = x.PropertyId, PropertyName = names.GetValueOrDefault(x.PropertyId, string.Empty),
                HasOwnPoints = x.HasOwnPoints
            })
            .OrderBy(x => x.PropertyName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.PropertyId)
            .ToList();
        return new OperationDataResult<List<ComplianceTemplateUsageModel>>(true, items);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Every group a follow-up rule names ("g=") is a live worker tag, or 400 before anything is written. Whether the
    /// group has members on a given property is checked when the follow-up is made, not here. Without the
    /// membership service no group can be checked, so a rule naming one is refused.
    /// </summary>
    private async Task RequireLiveGroupsAsync(ComplianceTemplateModel model, CancellationToken ct)
    {
        var groups = ComplianceTemplateValidator.FollowUpGroupIds(model);
        if (groups.Count == 0)
        {
            return;
        }

        var live = workerTags == null
            ? new HashSet<int>()
            : await workerTags.GetTagIdsWithLiveMembersAsync(ct).ConfigureAwait(false);
        if (!groups.All(live.Contains))
        {
            throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.RuleGroupUnknown);
        }
    }

    /// <summary>
    /// A type a template may be created as, copied into or switched to: a scheduled control, or a Logbook while the
    /// logbook switch is on; else 400. The eBoard task is refused until EB3.
    /// </summary>
    private async Task RequireCreatableTypeAsync(ControlTemplateType type, CancellationToken ct)
    {
        if (type == ControlTemplateType.ScheduledControl ||
            (type == ControlTemplateType.Logbook &&
             await LogbooksSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false)))
        {
            return;
        }

        throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.TemplateTypeNotCreatable);
    }

    /// <summary>An own-points template behind a live own-points task: 409 (its link sits on the main template's id).</summary>
    private async Task RequireOwnTaskNotLiveAsync(int templateId, CancellationToken ct)
    {
        if (ownPoints != null && await ownPoints.OwnTaskIsLiveAsync(templateId, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceControlSetErrors.TemplateInUse);
        }
    }

    private async Task<MicrotingDbContext> SdkAsync() =>
        (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();

    private static async Task<int> DanishIdAsync(MicrotingDbContext sdk, CancellationToken ct) =>
        await sdk.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == DanishCode)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The SDK has no Danish language");

    /// <summary>A live template that is not being created, or 404.</summary>
    private async Task<ControlTemplate> LiveTemplateAsync(int id, CancellationToken ct) =>
        await dbContext.ControlTemplates
            .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed && x.CheckListId != 0, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.TemplateNotFound);

    private static string NewKey() => Guid.NewGuid().ToString("N");

    /// <summary>The writer's spec of an editor field; only texts that pass the filters are written.</summary>
    private static ComplianceFieldSpec ToSpec(ComplianceFieldModel field, int? fieldId, string key, int index,
        Func<ComplianceFieldTextModel, bool> writeText,
        Func<ComplianceOptionModel, ComplianceOptionTextModel, bool> writeOptionText)
    {
        var options = ComplianceTemplateValidator.HasOptions(field.FieldType)
            ? field.Options.Select((option, order) => new ComplianceOptionSpec(option.Key!, order,
                option.Texts.Where(text => writeOptionText(option, text)).ToList())).ToList()
            : [];
        return new ComplianceFieldSpec(fieldId, key, field.FieldType, field.Required, index,
            field.Texts.Where(writeText).ToList(), options, field.UnitName, field.MinValue, field.MaxValue,
            field.DecimalCount, field.FrequencyUnit, field.FrequencyEvery);
    }

    /// <summary>
    /// Every field and option gets a Danish text (the SDK reads a form only with one per language, and the filler
    /// copies the Danish one), and options without a key get the next free number.
    /// </summary>
    private static void Complete(ComplianceFieldModel field, int danishId)
    {
        if (field.Texts.All(x => x.LanguageId != danishId))
        {
            field.Texts.Add(new ComplianceFieldTextModel { LanguageId = danishId, Label = string.Empty });
        }

        foreach (var option in field.Options.Where(o => o.Texts.All(x => x.LanguageId != danishId)))
        {
            option.Texts.Add(new ComplianceOptionTextModel { LanguageId = danishId, Text = string.Empty });
        }

        var next = field.Options
            .Select(x => int.TryParse(x.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max() + 1;
        foreach (var option in field.Options.Where(x => string.IsNullOrWhiteSpace(x.Key)))
        {
            option.Key = (next++).ToString(CultureInfo.InvariantCulture);
        }

        foreach (var option in field.Options)
        {
            option.Key = option.Key!.Trim();
        }
    }

    /// <summary>The template's text in one language, on the form and on its page; written only when it differs.</summary>
    internal static async Task WriteFormTextAsync(MicrotingDbContext sdk, int formId, int pageId,
        ComplianceTextModel text, CancellationToken ct)
    {
        foreach (var checkListId in new[] { formId, pageId })
        {
            var row = await sdk.CheckListTranslations
                .Where(x => x.CheckListId == checkListId && x.LanguageId == text.LanguageId &&
                            x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (row == null)
            {
                await new CheckListTranslation
                {
                    CheckListId = checkListId, LanguageId = text.LanguageId, Text = text.Name,
                    Description = text.Description
                }.Create(sdk).ConfigureAwait(false);
            }
            else if (row.Text != text.Name || row.Description != text.Description)
            {
                row.Text = text.Name;
                row.Description = text.Description;
                await row.Update(sdk).ConfigureAwait(false);
            }
        }
    }

    private static async Task<Dictionary<(int FieldId, string Key), int>> OptionIdsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> fieldIds, CancellationToken ct) =>
        (await sdk.FieldOptions.AsNoTracking()
            .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .Select(x => new { x.FieldId, x.Key, x.Id })
            .ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(x => (x.FieldId, x.Key))
        .ToDictionary(g => g.Key, g => g.First().Id);

    /// <summary>Soft-deletes the options of a field whose key is not kept, with their texts.</summary>
    private static async Task RemoveOptionsAsync(MicrotingDbContext sdk, int fieldId, IReadOnlySet<string> keep,
        CancellationToken ct)
    {
        var options = await sdk.FieldOptions
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var option in options.Where(x => !keep.Contains(x.Key)))
        {
            var texts = await sdk.FieldOptionTranslations
                .Where(x => x.FieldOptionId == option.Id && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var text in texts)
            {
                await text.Delete(sdk).ConfigureAwait(false);
            }

            await option.Delete(sdk).ConfigureAwait(false);
        }
    }

    /// <summary>The host editor's delete (soft: texts, options, the field) plus the field's key row and rules.</summary>
    private async Task RemoveFieldAsync(MicrotingDbContext sdk, int templateId, int fieldId, CancellationToken ct)
    {
        var translations = await sdk.FieldTranslations
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var translation in translations)
        {
            await translation.Delete(sdk).ConfigureAwait(false);
        }

        await RemoveOptionsAsync(sdk, fieldId, new HashSet<string>(), ct).ConfigureAwait(false);
        var field = await sdk.Fields.SingleAsync(x => x.Id == fieldId, ct).ConfigureAwait(false);
        await field.Delete(sdk).ConfigureAwait(false);

        var keys = await dbContext.ControlTemplateFields
            .Where(x => x.ControlTemplateId == templateId && x.FieldId == fieldId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var key in keys)
        {
            await key.Delete(dbContext).ConfigureAwait(false);
        }

        await formWriter.ReplaceRulesAsync(dbContext, fieldId, [], ct).ConfigureAwait(false);
    }

    private Task MarkEditedAsync(int templateId, ControlTextKind kind, int subjectId, int languageId,
        CancellationToken ct) => MarkEditedAsync(dbContext, templateId, kind, subjectId, languageId, ct);

    /// <summary>A live marker for the text; a removed one is revived (the marker is unique in any state).</summary>
    internal static async Task MarkEditedAsync(BackendConfigurationPnDbContext dbContext, int templateId,
        ControlTextKind kind, int subjectId, int languageId, CancellationToken ct)
    {
        var marker = await dbContext.ControlTranslationEdits
            .FirstOrDefaultAsync(x => x.ControlTemplateId == templateId && x.LanguageId == languageId &&
                                      x.TextKind == kind && x.SubjectId == subjectId, ct)
            .ConfigureAwait(false);
        if (marker == null)
        {
            await new ControlTranslationEdit
            {
                ControlTemplateId = templateId, LanguageId = languageId, TextKind = kind, SubjectId = subjectId
            }.Create(dbContext).ConfigureAwait(false);
        }
        else if (marker.WorkflowState == Removed)
        {
            marker.WorkflowState = Constants.WorkflowStates.Created;
            await marker.Update(dbContext).ConfigureAwait(false);
        }
    }

    /// <summary>What a template is today: the editor model and the stored texts by (kind, subject, language).</summary>
    private sealed record StoredTemplate(
        ComplianceTemplateModel Model,
        int PageId,
        IReadOnlyDictionary<(ControlTextKind, int, int), string?> Texts);

    private async Task<StoredTemplate> LoadAsync(MicrotingDbContext sdk, ControlTemplate row, CancellationToken ct)
    {
        var pageId = await ComplianceFormWriter.PageIdAsync(sdk, row.CheckListId, ct).ConfigureAwait(false);
        var texts = new Dictionary<(ControlTextKind, int, int), string?>();

        var formTexts = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => x.CheckListId == row.CheckListId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.LanguageId).Select(g => g.First())
            .OrderBy(x => x.LanguageId)
            .ToList();
        foreach (var text in formTexts)
        {
            texts[(ControlTextKind.TemplateName, row.CheckListId, text.LanguageId)] = text.Text;
            texts[(ControlTextKind.TemplateDescription, row.CheckListId, text.LanguageId)] = text.Description;
        }

        var typeNames = await sdk.FieldTypes.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Type, ct)
            .ConfigureAwait(false);
        var fields = await sdk.Fields.AsNoTracking()
            .Where(x => x.CheckListId == pageId && x.ParentFieldId == null && x.WorkflowState != Removed)
            .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var fieldIds = fields.Select(x => x.Id).ToList();
        var keys = (await dbContext.ControlTemplateFields.AsNoTracking()
                .Where(x => x.ControlTemplateId == row.Id && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.FieldId)
            .ToDictionary(g => g.Key, g => g.First());
        var fieldTexts = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.FieldId, x.LanguageId)).Select(g => g.First())
            .ToLookup(x => x.FieldId);
        var options = (await sdk.FieldOptions.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false))
            .OrderBy(x => int.TryParse(x.DisplayOrder, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? n
                : int.MaxValue)
            .ThenBy(x => x.Id)
            .ToLookup(x => x.FieldId);
        var optionIds = options.SelectMany(x => x).Select(x => x.Id).ToList();
        var optionTexts = (await sdk.FieldOptionTranslations.AsNoTracking()
                .Where(x => optionIds.Contains(x.FieldOptionId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.FieldOptionId, x.LanguageId)).Select(g => g.First())
            .ToLookup(x => x.FieldOptionId);
        var sops = await ComplianceTemplateSopService.SopsAsync(sdk,
            fields.Where(x => TypeOf(x) == Constants.FieldTypes.ShowPdf)
                .Select(x => x.Id).ToList(), ct).ConfigureAwait(false);
        var rules = (await dbContext.FieldRules.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.WorkflowState != Removed)
                .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.FieldId);

        var model = new ComplianceTemplateModel
        {
            Id = row.Id,
            Type = row.Type,
            FolderId = row.ControlFolderId,
            IsLocked = row.IsLocked,
            SourceVersion = row.SourceVersion,
            Texts = formTexts.Select(x => new ComplianceTextModel
                { LanguageId = x.LanguageId, Name = x.Text, Description = x.Description }).ToList(),
            Fields = fields.Select((field, index) => ToModel(field, index)).ToList()
        };
        return new StoredTemplate(model, pageId, texts);

        string TypeOf(SdkField field) =>
            field.FieldTypeId is { } typeId ? typeNames.GetValueOrDefault(typeId, string.Empty) : string.Empty;

        ComplianceFieldModel ToModel(SdkField field, int index)
        {
            keys.TryGetValue(field.Id, out var key);
            foreach (var text in fieldTexts[field.Id])
            {
                texts[(ControlTextKind.FieldLabel, field.Id, text.LanguageId)] = text.Text;
                texts[(ControlTextKind.FieldDescription, field.Id, text.LanguageId)] = text.Description;
            }

            var type = TypeOf(field);
            var isNumber = type == Constants.FieldTypes.Number;
            return new ComplianceFieldModel
            {
                FieldId = field.Id,
                FieldKey = key?.FieldKey,
                FieldType = type,
                Required = field.Mandatory == 1,
                DisplayIndex = index,
                Texts = fieldTexts[field.Id].OrderBy(x => x.LanguageId).Select(x => new ComplianceFieldTextModel
                    { LanguageId = x.LanguageId, Label = x.Text, Description = x.Description }).ToList(),
                Options = options[field.Id].Select(option =>
                {
                    foreach (var text in optionTexts[option.Id])
                    {
                        texts[(ControlTextKind.OptionText, option.Id, text.LanguageId)] = text.Text;
                    }

                    return new ComplianceOptionModel
                    {
                        FieldOptionId = option.Id,
                        Key = option.Key,
                        Texts = optionTexts[option.Id].OrderBy(x => x.LanguageId).Select(x =>
                            new ComplianceOptionTextModel { LanguageId = x.LanguageId, Text = x.Text }).ToList()
                    };
                }).ToList(),
                UnitName = isNumber ? field.UnitName : null,
                MinValue = isNumber ? field.MinValue : null,
                MaxValue = isNumber ? field.MaxValue : null,
                DecimalCount = isNumber ? field.DecimalCount : null,
                FrequencyUnit = field.FrequencyUnit,
                FrequencyEvery = field.FrequencyEvery,
                Retired = key?.RetiredInVersion != null,
                Rules = rules[field.Id].Select(x => new ComplianceFieldRuleModel
                {
                    Condition = x.Condition, ConditionValue = x.ConditionValue, Action = x.Action,
                    ActionValue = x.ActionValue
                }).ToList(),
                Sop = sops.GetValueOrDefault(field.Id)
            };
        }
    }

    /// <summary>
    /// Compares the saved texts with the stored ones. A Danish text that is new or changed is translated after the
    /// save; a text in another language that changed (or is new and not empty) was edited by hand and gets a marker,
    /// so the translation filler leaves it alone. Null and empty are the same text.
    /// </summary>
    private sealed class TextDiff(IReadOnlyDictionary<(ControlTextKind, int, int), string?> stored, int danishId)
    {
        public HashSet<(ControlTextKind Kind, int SubjectId)> ChangedDanish { get; } = [];

        public List<(ControlTextKind Kind, int SubjectId, int LanguageId)> EditedTranslations { get; } = [];

        /// <summary>
        /// Records the text; true when it is to be written: it differs from the stored one, and it is Danish, replaces
        /// a stored text or is not empty.
        /// </summary>
        public bool Visit(ControlTextKind kind, int subjectId, int languageId, string? value)
        {
            var exists = stored.TryGetValue((kind, subjectId, languageId), out var old);
            if (exists && (old ?? string.Empty) == (value ?? string.Empty))
            {
                return false;
            }

            if (languageId == danishId)
            {
                ChangedDanish.Add((kind, subjectId));
                return true;
            }

            if (!exists && string.IsNullOrEmpty(value))
            {
                return false;
            }

            EditedTranslations.Add((kind, subjectId, languageId));
            return true;
        }
    }
}
