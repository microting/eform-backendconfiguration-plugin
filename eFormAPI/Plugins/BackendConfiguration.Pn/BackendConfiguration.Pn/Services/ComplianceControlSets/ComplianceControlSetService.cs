#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <inheritdoc />
public sealed class ComplianceControlSetService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper) : IComplianceControlSetService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string CopySuffix = " (kopi)";

    /// <summary>"Hver måned": the fallback of a template whose fields are all "Altid" when none is sent (decision 11).</summary>
    private const int DefaultFallbackType = 3;
    private const int DefaultFallbackEvery = 1;

    // ------------------------------------------------------------------ reading

    public async Task<OperationDataResult<List<ControlSetListItemModel>>> ListAsync(CancellationToken ct = default)
    {
        var sets = await dbContext.ControlSets.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name, x.IsLocked, x.UpdatedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        var setIds = sets.Select(x => x.Id).ToList();
        var rows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId))
            .Select(x => new { x.ControlSetId, x.UpdatedAt, Live = x.WorkflowState != Removed })
            .ToListAsync(ct).ConfigureAwait(false);
        var rollouts = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ControlSetId })
            .ToListAsync(ct).ConfigureAwait(false);
        var rolloutIds = rollouts.Select(x => x.Id).ToList();
        var lastRunOf = (await dbContext.ControlRolloutRuns.AsNoTracking()
                .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
                .Select(x => new { x.ControlRolloutId, x.StartedAt })
                .ToListAsync(ct).ConfigureAwait(false))
            .Join(rollouts, run => run.ControlRolloutId, rollout => rollout.Id,
                (run, rollout) => new { rollout.ControlSetId, run.StartedAt })
            .GroupBy(x => x.ControlSetId)
            .ToDictionary(g => g.Key, g => g.Max(x => x.StartedAt));

        var items = sets.Select(set =>
            {
                var setRows = rows.Where(x => x.ControlSetId == set.Id).ToList();
                var lastChange = setRows.Select(x => x.UpdatedAt).Append(set.UpdatedAt).Max();
                return new ControlSetListItemModel
                {
                    Id = set.Id,
                    Name = set.Name,
                    IsLocked = set.IsLocked,
                    TemplateCount = setRows.Count(x => x.Live),
                    UpdatedSinceLastRun = lastRunOf.TryGetValue(set.Id, out var lastRun) && lastChange > lastRun
                };
            })
            .OrderByDescending(x => x.IsLocked)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Id)
            .ToList();
        return new OperationDataResult<List<ControlSetListItemModel>>(true, items);
    }

    public async Task<OperationDataResult<ControlSetModel>> GetAsync(int id, CancellationToken ct = default)
    {
        var set = await LiveSetAsync(id, ct).ConfigureAwait(false);
        var rows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == id && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var facts = await TemplateFactsAsync(rows.Select(x => x.ControlTemplateId).ToList(), ct).ConfigureAwait(false);

        return new OperationDataResult<ControlSetModel>(true, new ControlSetModel
        {
            Id = set.Id,
            Name = set.Name,
            Description = set.Description,
            IsLocked = set.IsLocked,
            Templates = rows.Select(row =>
            {
                var fact = facts.GetValueOrDefault(row.ControlTemplateId) ?? TemplateFacts.Empty;
                return new ControlSetTemplateModel
                {
                    ControlTemplateId = row.ControlTemplateId,
                    TemplateName = fact.Name,
                    SortOrder = row.SortOrder,
                    AppliesTo = row.AppliesTo,
                    FallbackRepeatType = row.FallbackRepeatType,
                    FallbackRepeatEvery = row.FallbackRepeatEvery,
                    RhythmText = fact.RhythmText(row.FallbackRepeatType, row.FallbackRepeatEvery),
                    FieldCount = fact.FieldCount
                };
            }).ToList()
        });
    }

    // ------------------------------------------------------------------ writing

    public async Task<OperationDataResult<int>> CreateAsync(ControlSetCreateModel model, CancellationToken ct = default)
    {
        RequireValidTexts(model);
        var set = new ControlSet { Name = model.Name!.Trim(), Description = Description(model) };
        await set.Create(dbContext).ConfigureAwait(false);
        return new OperationDataResult<int>(true, set.Id);
    }

    public async Task<OperationResult> UpdateAsync(int id, ControlSetCreateModel model, CancellationToken ct = default)
    {
        var set = await UnlockedSetAsync(id, ct).ConfigureAwait(false);
        RequireValidTexts(model);
        set.Name = model.Name!.Trim();
        set.Description = Description(model);
        await set.Update(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        var set = await UnlockedSetAsync(id, ct).ConfigureAwait(false);
        if (await dbContext.ControlRollouts.AnyAsync(x => x.ControlSetId == id && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(ComplianceControlSetErrors.SetInRollout);
        }

        var rows = await dbContext.ControlSetTemplates
            .Where(x => x.ControlSetId == id && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var row in rows)
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        await set.Delete(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationDataResult<int>> CopyAsync(int id, CancellationToken ct = default)
    {
        var source = await LiveSetAsync(id, ct).ConfigureAwait(false);
        var rows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == id && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var name = source.Name.Length > ControlSetValidator.NameMaxLength - CopySuffix.Length
            ? source.Name[..(ControlSetValidator.NameMaxLength - CopySuffix.Length)].TrimEnd()
            : source.Name;
        var copy = new ControlSet { Name = name + CopySuffix, Description = source.Description, SourceSetId = source.Id };
        await copy.Create(dbContext).ConfigureAwait(false);
        foreach (var row in rows)
        {
            await new ControlSetTemplate
            {
                ControlSetId = copy.Id, ControlTemplateId = row.ControlTemplateId, SortOrder = row.SortOrder,
                AppliesTo = row.AppliesTo, FallbackRepeatType = row.FallbackRepeatType,
                FallbackRepeatEvery = row.FallbackRepeatEvery
            }.Create(dbContext).ConfigureAwait(false);
        }

        return new OperationDataResult<int>(true, copy.Id);
    }

    public async Task<OperationResult> ReplaceTemplatesAsync(int id, List<ControlSetTemplateModel> templates,
        CancellationToken ct = default)
    {
        await UnlockedSetAsync(id, ct).ConfigureAwait(false);
        var errors = ControlSetValidator.ValidateTemplates(templates);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        var templateIds = templates.Select(x => x.ControlTemplateId).Distinct().ToList();
        var usable = await dbContext.ControlTemplates.AsNoTracking()
            .CountAsync(x => templateIds.Contains(x.Id) && x.WorkflowState != Removed &&
                             x.Type == ControlTemplateType.ScheduledControl && x.CheckListId > 0 &&
                             !dbContext.ControlOwnPointForms.Any(f => f.ControlTemplateId == x.Id &&
                                                                      f.WorkflowState != Removed), ct)
            .ConfigureAwait(false);
        if (usable != templateIds.Count)
        {
            throw ComplianceRequestException.BadRequest(ComplianceControlSetErrors.TemplateNotUsable);
        }

        var needsDefault = templates.Where(x => x.FallbackRepeatType == null).Select(x => x.ControlTemplateId)
            .Distinct().ToList();
        var facts = await TemplateFactsAsync(needsDefault, ct).ConfigureAwait(false);

        // The key (set, template, applies to) is unique in any state: a row that was removed comes back.
        var existing = await dbContext.ControlSetTemplates.Where(x => x.ControlSetId == id)
            .ToListAsync(ct).ConfigureAwait(false);
        var kept = new HashSet<int>();
        for (var order = 0; order < templates.Count; order++)
        {
            var item = templates[order];
            var (fallbackType, fallbackEvery) = (item.FallbackRepeatType, item.FallbackRepeatEvery);
            if (fallbackType == null && facts.GetValueOrDefault(item.ControlTemplateId)?.AllAltid == true)
            {
                (fallbackType, fallbackEvery) = (DefaultFallbackType, DefaultFallbackEvery);
            }

            var row = existing.FirstOrDefault(x => x.ControlTemplateId == item.ControlTemplateId &&
                                                   x.AppliesTo == item.AppliesTo);
            if (row == null)
            {
                row = new ControlSetTemplate
                {
                    ControlSetId = id, ControlTemplateId = item.ControlTemplateId, AppliesTo = item.AppliesTo,
                    SortOrder = order, FallbackRepeatType = fallbackType, FallbackRepeatEvery = fallbackEvery
                };
                await row.Create(dbContext).ConfigureAwait(false);
            }
            else
            {
                row.SortOrder = order;
                row.FallbackRepeatType = fallbackType;
                row.FallbackRepeatEvery = fallbackEvery;
                row.WorkflowState = Constants.WorkflowStates.Created;
                await row.Update(dbContext).ConfigureAwait(false);
            }

            kept.Add(row.Id);
        }

        foreach (var row in existing.Where(x => !kept.Contains(x.Id) && x.WorkflowState != Removed))
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<ControlSet> LiveSetAsync(int id, CancellationToken ct) =>
        await dbContext.ControlSets.FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceControlSetErrors.SetNotFound);

    private async Task<ControlSet> UnlockedSetAsync(int id, CancellationToken ct)
    {
        var set = await LiveSetAsync(id, ct).ConfigureAwait(false);
        return set.IsLocked ? throw ComplianceRequestException.Conflict(ComplianceControlSetErrors.SetLocked) : set;
    }

    private static void RequireValidTexts(ControlSetCreateModel model)
    {
        var errors = ControlSetValidator.ValidateTexts(model);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }
    }

    private static string? Description(ControlSetCreateModel model) =>
        string.IsNullOrWhiteSpace(model.Description) ? null : model.Description.Trim();

    /// <summary>What a set shows of a template: its Danish name, its fields and their "Vis feltet".</summary>
    private sealed record TemplateFacts(string Name, int FieldCount, IReadOnlyList<ControlRhythmField> RhythmFields,
        IReadOnlyDictionary<int, string> Labels)
    {
        public static readonly TemplateFacts Empty = new(string.Empty, 0, [], new Dictionary<int, string>());

        public bool AllAltid => ControlRhythmCalculator.Compute(RhythmFields, null, null).FromFallback;

        public string RhythmText(int? fallbackType, int? fallbackEvery)
        {
            var result = ControlRhythmCalculator.Compute(RhythmFields, fallbackType, fallbackEvery);
            return result.Rhythm is { } rhythm
                ? ControlRhythmText.Danish(rhythm,
                    result.DrivingFieldId is { } fieldId ? Labels.GetValueOrDefault(fieldId) : null)
                : result.SkipReason ?? string.Empty;
        }
    }

    /// <summary>
    /// The facts of the templates, by template id. A field retired by a later version of a locked template counts in
    /// <see cref="TemplateFacts.FieldCount"/> (as the template list counts it) but sets no rhythm.
    /// </summary>
    private async Task<Dictionary<int, TemplateFacts>> TemplateFactsAsync(IReadOnlyCollection<int> templateIds,
        CancellationToken ct)
    {
        if (templateIds.Count == 0)
        {
            return new Dictionary<int, TemplateFacts>();
        }

        var templates = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id))
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        var retired = (await dbContext.ControlTemplateFields.AsNoTracking()
                .Where(x => templateIds.Contains(x.ControlTemplateId) && x.WorkflowState != Removed &&
                            x.RetiredInVersion != null)
                .Select(x => x.FieldId)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await sdk.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var formIds = templates.Select(x => x.CheckListId).ToList();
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
            .Select(x => new { x.Id, PageId = x.CheckListId!.Value, x.DisplayIndex, x.FrequencyUnit, x.FrequencyEvery })
            .ToListAsync(ct).ConfigureAwait(false);
        var fieldIds = fields.Select(x => x.Id).ToList();
        var labels = (await sdk.FieldTranslations.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.FieldId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.FieldId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? string.Empty);
        var fieldsByForm = fields
            .Join(pages, f => f.PageId, p => p.Id, (f, p) => new { p.ParentId, Field = f })
            .GroupBy(x => x.ParentId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Field).OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id).ToList());

        return templates.ToDictionary(t => t.Id, t =>
        {
            var formFields = fieldsByForm.GetValueOrDefault(t.CheckListId) ?? [];
            return new TemplateFacts(
                names.GetValueOrDefault(t.CheckListId, string.Empty),
                formFields.Count,
                formFields.Where(x => !retired.Contains(x.Id))
                    .Select(x => new ControlRhythmField(x.Id, x.FrequencyUnit, x.FrequencyEvery)).ToList(),
                formFields.ToDictionary(x => x.Id, x => labels.GetValueOrDefault(x.Id, string.Empty)));
        });
    }
}
