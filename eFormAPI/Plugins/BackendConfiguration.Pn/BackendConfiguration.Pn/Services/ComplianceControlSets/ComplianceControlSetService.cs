#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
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
    IEFormCoreService coreHelper,
    SharedCalendarCache? sharedCalendarCache = null) : IComplianceControlSetService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string CopySuffix = " (kopi)";

    /// <summary>The name of Microting's set, which an own set cannot have.</summary>
    private const string ReservedName = "Miljøtilsyn";

    /// <summary>"Opretter" shows the first four task names, then "og N mere".</summary>
    private const int TaskNamesShown = 4;

    /// <summary>"Hver måned": the fallback of a template whose fields are all "Altid" when none is sent (decision 11).</summary>
    private const int DefaultFallbackType = 3;
    private const int DefaultFallbackEvery = 1;

    // ------------------------------------------------------------------ reading

    public async Task<OperationDataResult<List<ControlSetListItemModel>>> ListAsync(CancellationToken ct = default)
    {
        var sets = await dbContext.ControlSets.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Name, x.IsLocked, x.SourceKey, x.UpdatedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        var setIds = sets.Select(x => x.Id).ToList();
        var rows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId))
            .Select(x => new
            {
                x.Id, x.ControlSetId, x.ControlTemplateId, x.SortOrder, x.UpdatedAt, Live = x.WorkflowState != Removed
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var rollouts = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ControlSetId })
            .ToListAsync(ct).ConfigureAwait(false);
        var rolloutIds = rollouts.Select(x => x.Id).ToList();
        var runs = await dbContext.ControlRolloutRuns.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
            .Select(x => new { x.ControlRolloutId, x.StartedAt, x.RunNumber })
            .ToListAsync(ct).ConfigureAwait(false);
        var lastRunOf = runs
            .Join(rollouts, run => run.ControlRolloutId, rollout => rollout.Id,
                (run, rollout) => new { rollout.ControlSetId, run.StartedAt })
            .GroupBy(x => x.ControlSetId)
            .ToDictionary(g => g.Key, g => g.Max(x => x.StartedAt));
        // "Its run": the newest live rollout of the set (a set with several, made before E2, uses the newest).
        var newestRolloutOf = rollouts.GroupBy(x => x.ControlSetId).ToDictionary(g => g.Key, g => g.Max(x => x.Id));
        var newestIds = newestRolloutOf.Values.ToList();
        var propertyCountOf = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => newestIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
            .GroupBy(x => x.ControlRolloutId)
            .Select(g => new { RolloutId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RolloutId, x => x.Count, ct).ConfigureAwait(false);
        var firstRowsOf = rows.Where(x => x.Live)
            .GroupBy(x => x.ControlSetId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Take(TaskNamesShown)
                .Select(x => x.ControlTemplateId).ToList());
        var names = await DanishNamesAsync(firstRowsOf.Values.SelectMany(x => x).Distinct().ToList(), ct)
            .ConfigureAwait(false);

        var rowsOf = rows.ToLookup(x => x.ControlSetId);
        var runsOf = runs.ToLookup(x => x.ControlRolloutId);
        var items = sets.Select(set =>
            {
                var setRows = rowsOf[set.Id].ToList();
                var lastChange = setRows.Select(x => x.UpdatedAt).Append(set.UpdatedAt).Max();
                var rolloutId = newestRolloutOf.TryGetValue(set.Id, out var newest) ? newest : (int?)null;
                var rolloutRuns = rolloutId is { } newestId ? runsOf[newestId].ToList() : [];
                return new ControlSetListItemModel
                {
                    Id = set.Id,
                    Name = set.Name,
                    IsLocked = set.IsLocked,
                    Kind = IsMiljoetilsyn(set.IsLocked, set.SourceKey) ? ControlSetKinds.Miljoetilsyn : ControlSetKinds.Own,
                    TemplateCount = setRows.Count(x => x.Live),
                    UpdatedSinceLastRun = lastRunOf.TryGetValue(set.Id, out var lastRun) && lastChange > lastRun,
                    RolloutId = rolloutId,
                    RunCount = rolloutRuns.Select(x => x.RunNumber).DefaultIfEmpty().Max(),
                    LastRunAt = rolloutRuns.Max(x => (DateTime?)DateTime.SpecifyKind(x.StartedAt, DateTimeKind.Utc)),
                    PropertyCount = rolloutId is { } id ? propertyCountOf.GetValueOrDefault(id) : 0,
                    TaskNames = (firstRowsOf.GetValueOrDefault(set.Id) ?? [])
                        .Select(x => names.GetValueOrDefault(x, string.Empty)).ToList()
                };
            })
            // Miljøtilsyn first, then the other locked sets, then the own ones by name.
            .OrderByDescending(x => x.Kind == ControlSetKinds.Miljoetilsyn)
            .ThenByDescending(x => x.IsLocked)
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
        var name = model.Name!.Trim();
        await RequireFreeNameAsync(name, null, ct).ConfigureAwait(false);
        if (model.Templates != null)
        {
            await RequireValidTemplatesAsync(model.Templates, requireOne: true, ct).ConfigureAwait(false);
        }

        // "Ny kontrol": the set and its templates in one transaction, so a refused list leaves no empty set.
        var id = await InTransactionAsync(async () =>
        {
            var set = new ControlSet { Name = name, Description = Description(model) };
            await set.Create(dbContext).ConfigureAwait(false);
            if (model.Templates != null)
            {
                await WriteTemplatesAsync(set.Id, model.Templates, ct).ConfigureAwait(false);
            }

            return set.Id;
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, id);
    }

    public async Task<OperationResult> UpdateAsync(int id, ControlSetCreateModel model, CancellationToken ct = default)
    {
        // Read here for the 404 and 409 before the 400s, and again in the transaction, which clears the tracker.
        var stored = await UnlockedSetAsync(id, ct).ConfigureAwait(false);
        RequireValidTexts(model);
        var name = model.Name!.Trim();
        // An unchanged name is not checked again: two sets that shared a name before E1 stay editable.
        if (!string.Equals(stored.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase))
        {
            await RequireFreeNameAsync(name, id, ct).ConfigureAwait(false);
        }

        if (model.Templates != null)
        {
            await RequireValidTemplatesAsync(model.Templates, requireOne: true, ct).ConfigureAwait(false);
        }

        // "Redigér kontrol": the name and the templates in one transaction.
        await InTransactionAsync(async () =>
        {
            var set = await UnlockedSetAsync(id, ct).ConfigureAwait(false);
            set.Name = name;
            set.Description = Description(model);
            await set.Update(dbContext).ConfigureAwait(false);
            if (model.Templates != null)
            {
                await WriteTemplatesAsync(id, model.Templates, ct).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// Allowed after a run too (call 5): the set and its rows are soft-deleted; its rollout stays for Planlægning,
    /// where the setup is removed with "Nulstil kørsel", and can no longer be run.
    /// </summary>
    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        // The set and its rows go together, so a run never reads the set live with its rows gone.
        await InTransactionAsync(async () =>
        {
            var set = await UnlockedSetAsync(id, ct).ConfigureAwait(false);
            var rows = await dbContext.ControlSetTemplates
                .Where(x => x.ControlSetId == id && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                await row.Delete(dbContext).ConfigureAwait(false);
            }

            await set.Delete(dbContext).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        // A shared calendar that showed the set (its properties have the set's controls) must not keep serving it
        // from the cache.
        var shownOn = await dbContext.ControlTaskLinks.AsNoTracking()
            .Join(dbContext.ControlRollouts.Where(x => x.ControlSetId == id), link => link.ControlRolloutId,
                rollout => rollout.Id, (link, _) => link.PropertyId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var propertyId in shownOn)
        {
            sharedCalendarCache?.EvictProperty(propertyId);
        }

        return new OperationResult(true);
    }

    public async Task<OperationDataResult<int>> CopyAsync(int id, CancellationToken ct = default)
    {
        var source = await LiveSetAsync(id, ct).ConfigureAwait(false);
        var rows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == id && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var flatten = source.IsLocked;
        if (flatten)
        {
            // A copy of Microting's set is an own control: each template once, on the property (call 4). Its
            // per-place, tank and section rows have no meaning without the Miljøtilsyn setup.
            rows = rows.GroupBy(x => x.ControlTemplateId).Select(g => g.First()).ToList();
        }

        var copy = new ControlSet
        {
            Name = await CopyNameAsync(source.Name, ct).ConfigureAwait(false), Description = source.Description,
            SourceSetId = source.Id
        };
        await copy.Create(dbContext).ConfigureAwait(false);
        for (var order = 0; order < rows.Count; order++)
        {
            var row = rows[order];
            await new ControlSetTemplate
            {
                ControlSetId = copy.Id, ControlTemplateId = row.ControlTemplateId,
                SortOrder = flatten ? order : row.SortOrder,
                AppliesTo = flatten ? ControlAppliesTo.Property : row.AppliesTo,
                FallbackRepeatType = row.FallbackRepeatType, FallbackRepeatEvery = row.FallbackRepeatEvery
            }.Create(dbContext).ConfigureAwait(false);
        }

        return new OperationDataResult<int>(true, copy.Id);
    }

    public async Task<OperationResult> ReplaceTemplatesAsync(int id, List<ControlSetTemplateModel> templates,
        CancellationToken ct = default)
    {
        await UnlockedSetAsync(id, ct).ConfigureAwait(false);
        await RequireValidTemplatesAsync(templates, requireOne: false, ct).ConfigureAwait(false);
        await WriteTemplatesAsync(id, templates, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>The list's error keys, then whether every template is a live, usable "Planlagt kontrol".</summary>
    private async Task RequireValidTemplatesAsync(IReadOnlyList<ControlSetTemplateModel> templates, bool requireOne,
        CancellationToken ct)
    {
        var errors = ControlSetValidator.ValidateTemplates(templates);
        if (requireOne && templates.Count == 0)
        {
            errors.Add(ComplianceControlSetErrors.SetNoTemplates);
        }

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
    }

    /// <summary>The set's rows become <paramref name="templates"/>, in order; validated by the caller.</summary>
    private async Task WriteTemplatesAsync(int id, IReadOnlyList<ControlSetTemplateModel> templates,
        CancellationToken ct)
    {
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

    /// <summary>Microting's locked "Miljøtilsyn", published from Resources/ComplianceSets/miljoetilsyn.json.</summary>
    internal static bool IsMiljoetilsyn(bool isLocked, string? sourceKey) =>
        isLocked && sourceKey == ControlSetKinds.Miljoetilsyn;

    /// <summary>
    /// A name is free when no other live own set has it and it is not "Miljøtilsyn" (case and outer spaces
    /// ignored): Skallen's "Navnet er allerede brugt".
    /// </summary>
    private async Task RequireFreeNameAsync(string name, int? exceptId, CancellationToken ct)
    {
        if (!await IsFreeNameAsync(name, exceptId, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(ComplianceControlSetErrors.SetNameTaken);
        }
    }

    private async Task<bool> IsFreeNameAsync(string name, int? exceptId, CancellationToken ct) =>
        IsFree(name, await TakenNamesAsync(exceptId, ct).ConfigureAwait(false));

    private static bool IsFree(string name, IReadOnlySet<string> taken) =>
        !string.Equals(name.Trim(), ReservedName, StringComparison.CurrentCultureIgnoreCase) && !taken.Contains(name.Trim());

    /// <summary>
    /// The trimmed names of the other live own sets, compared case-insensitively in memory: the column's collation
    /// must not decide what "the same name" is.
    /// </summary>
    private async Task<HashSet<string>> TakenNamesAsync(int? exceptId, CancellationToken ct) =>
        (await dbContext.ControlSets.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && !x.IsLocked && x.Id != exceptId)
            .Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false))
        .Select(x => x.Trim())
        .ToHashSet(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>"&lt;name&gt; (kopi)", or "(kopi 2)", "(kopi 3)" … when that is taken; within the name's length.</summary>
    private async Task<string> CopyNameAsync(string sourceName, CancellationToken ct)
    {
        var taken = await TakenNamesAsync(null, ct).ConfigureAwait(false);
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? CopySuffix : $" (kopi {n})";
            var stem = sourceName.Length > ControlSetValidator.NameMaxLength - suffix.Length
                ? sourceName[..(ControlSetValidator.NameMaxLength - suffix.Length)].TrimEnd()
                : sourceName;
            if (IsFree(stem + suffix, taken))
            {
                return stem + suffix;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction through the execution strategy, which reruns the whole
    /// delegate after a transient failure; each attempt starts with a cleared change tracker.
    /// </summary>
    private Task InTransactionAsync(Func<Task> work, CancellationToken ct) =>
        InTransactionAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, ct);

    private Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            var result = await work().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        });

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
        var danishId = await DanishIdAsync(sdk, ct).ConfigureAwait(false);
        var formIds = templates.Select(x => x.CheckListId).ToList();
        var names = await FormNamesAsync(sdk, danishId, formIds, ct).ConfigureAwait(false);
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

    /// <summary>The Danish names of the templates, by template id.</summary>
    private async Task<Dictionary<int, string>> DanishNamesAsync(IReadOnlyCollection<int> templateIds,
        CancellationToken ct)
    {
        if (templateIds.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var forms = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id))
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var names = await FormNamesAsync(sdk, await DanishIdAsync(sdk, ct).ConfigureAwait(false),
            forms.Select(x => x.CheckListId).ToList(), ct).ConfigureAwait(false);
        return forms.ToDictionary(x => x.Id, x => names.GetValueOrDefault(x.CheckListId, string.Empty));
    }

    private static Task<int> DanishIdAsync(MicrotingDbContext sdk, CancellationToken ct) =>
        sdk.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>The Danish name of each eForm, by its id.</summary>
    private static async Task<Dictionary<int, string>> FormNamesAsync(MicrotingDbContext sdk, int danishId,
        IReadOnlyCollection<int> formIds, CancellationToken ct) =>
        (await sdk.CheckListTranslations.AsNoTracking()
            .Where(x => formIds.Contains(x.CheckListId) && x.LanguageId == danishId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .Select(x => new { x.CheckListId, x.Text })
            .ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(x => x.CheckListId)
        .ToDictionary(g => g.Key, g => g.First().Text ?? string.Empty);
}
