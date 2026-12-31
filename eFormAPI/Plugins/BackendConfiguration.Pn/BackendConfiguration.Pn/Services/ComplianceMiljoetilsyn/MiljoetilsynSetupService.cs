#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <summary>
/// "Egenkontrol › Program › Miljøtilsyn" (E3, spec section 5): the property list and step 1 (Kontrolplan,
/// Miljøteknologi and Gyllebeholdere). An element is a set row of the locked Miljøtilsyn set; it is on for a property
/// while a live <see cref="ControlSetupElement"/> row (place 0) of the Miljøtilsyn rollout says so. A tank is a shared
/// outdoor area with the Compliance module row and a <see cref="PropertyTank"/> row; Nedlæg and Genopret are the
/// shared areas' Afslut and Genåbn, so a closed tank keeps its controls' history.
/// </summary>
/// <remarks>
/// Nothing here runs the rollout: step 1 only records the choices and adds the property to the Miljøtilsyn setup. The
/// old "03. Flydelag" areas, their rules and tasks are only read (R3 A: "Kører i den gamle opsætning").
/// </remarks>
public sealed partial class MiljoetilsynSetupService(
    BackendConfigurationPnDbContext db,
    SharedLocationService shared,
    IEFormCoreService coreHelper)
{
    internal const string SetSourceKey = "miljoetilsyn";
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int MaxReasonLength = 500;
    private const int LockTimeoutSeconds = 30;

    private static readonly StringComparer DanishNames = StringComparer.Create(new CultureInfo("da-DK"), true);

    internal static readonly ControlAppliesTo[] TankRows =
    [
        ControlAppliesTo.EachOpenTank, ControlAppliesTo.EachOpenTankWithAlarm, ControlAppliesTo.EachClosedTank,
        ControlAppliesTo.EachClosedTankWithAlarm
    ];

    // ------------------------------------------------------------------ reading

    public async Task<OperationDataResult<MiljoetilsynPropertyListModel>> ListPropertiesAsync(CancellationToken ct = default)
    {
        var properties = await db.Properties.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new MiljoetilsynPropertyRow
            {
                Id = x.Id, Name = x.Name, Address = x.Address, ZipCode = x.ZipCode, City = x.City, Chr = x.CHR,
                Cvr = x.CVR, OwnerName = x.OwnerName
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var model = new MiljoetilsynPropertyListModel
        {
            Items = properties.OrderBy(x => x.Name, DanishNames).ThenBy(x => x.Id).ToList()
        };

        var set = await SetAsync(ct).ConfigureAwait(false);
        model.SetPublished = set != null;
        var ids = properties.Select(x => x.Id).ToList();
        var tanks = await OpenTankCountsAsync(ids, ct).ConfigureAwait(false);
        foreach (var row in model.Items)
        {
            row.TankCount = tanks.GetValueOrDefault(row.Id);
        }

        if (set == null || await RolloutIdAsync(set.Id, ct).ConfigureAwait(false) is not { } rolloutId)
        {
            return new OperationDataResult<MiljoetilsynPropertyListModel>(true, model);
        }

        var groupOf = (await ElementRowsAsync(set.Id, ct).ConfigureAwait(false)).ToDictionary(x => x.SetTemplateId);
        var elements = await LiveElements(rolloutId)
            .Select(x => new { x.PropertyId, x.ControlSetTemplateId, x.LocationKey })
            .ToListAsync(ct).ConfigureAwait(false);
        var setUp = (await db.ControlRolloutProperties.AsNoTracking()
                .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
                .Select(x => x.PropertyId)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var byProperty = elements.ToLookup(x => x.PropertyId);
        foreach (var row in model.Items)
        {
            var own = byProperty[row.Id].ToList();
            var onProperty = own.Where(x => x.LocationKey == 0)
                .Select(x => groupOf.GetValueOrDefault(x.ControlSetTemplateId)).OfType<ElementRow>().ToList();
            row.ControlPlanCount = onProperty.Count(x => x.Group.IsControlPlan);
            row.TechnologyCount = onProperty.Count(x => x.Group.IsTechnology);
            row.StallSectionCount = own.Where(x => x.LocationKey != 0).Select(x => x.LocationKey).Distinct().Count();
            row.IsSetUp = setUp.Contains(row.Id);
        }

        return new OperationDataResult<MiljoetilsynPropertyListModel>(true, model);
    }

    public async Task<OperationDataResult<MiljoetilsynSetupModel>> GetSetupAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var properties = await RequirePropertiesAsync(propertyIds, ct).ConfigureAwait(false);
        var rows = await ElementRowsAsync(set.Id, ct).ConfigureAwait(false);
        var ids = properties.Keys.ToList();
        var on = await LoadOnSetAsync(set.Id, ids, ct).ConfigureAwait(false);

        // The general "Fodersystem" is no longer offered (Skallen has Tørfoder- and Vådfodersystem); the row stays in the
        // set, and a property that already has it ticked keeps showing it so saving never drops it.
        var retired = await RetiredRowIdsAsync(rows, ct).ConfigureAwait(false);
        var onRows = on.Select(x => x.SetTemplateId).ToHashSet();
        rows = rows.Where(x => !retired.Contains(x.SetTemplateId) || onRows.Contains(x.SetTemplateId)).ToList();

        var names = await DanishTemplateNamesAsync(rows.Select(x => x.TemplateId).ToList(), ct).ConfigureAwait(false);

        var model = new MiljoetilsynSetupModel
        {
            Groups = rows.GroupBy(x => x.Group)
                .OrderBy(g => g.Key.SortOrder).ThenBy(g => g.Key.Name, DanishNames)
                .Select(g => new MiljoetilsynElementGroup
                {
                    Name = g.Key.Name,
                    Elements = g.Select(x => new MiljoetilsynElement
                    {
                        SetTemplateId = x.SetTemplateId, Name = names.GetValueOrDefault(x.TemplateId, string.Empty),
                        Retired = retired.Contains(x.SetTemplateId)
                    }).ToList()
                })
                .ToList()
        };

        var rowIds = rows.Select(x => x.SetTemplateId).ToList();
        var tanks = (await TanksAsync(ids, ct).ConfigureAwait(false)).ToLookup(x => x.PropertyId, x => x.Tank);
        var oldTanks = await OldTanksAsync(ids, ct).ConfigureAwait(false);
        foreach (var propertyId in propertyIds.Distinct())
        {
            model.Properties.Add(new MiljoetilsynPropertySetup
            {
                PropertyId = propertyId,
                Name = properties[propertyId],
                // In set order, as the columns.
                ElementIds = rowIds.Where(id => on.Contains((propertyId, id))).ToList(),
                Tanks = tanks[propertyId].ToList(),
                OldTanks = oldTanks.GetValueOrDefault(propertyId) ?? []
            });
        }

        return new OperationDataResult<MiljoetilsynSetupModel>(true, model);
    }

    /// <summary>The (property, element row) pairs that are live in the rollout for these properties (empty without one).</summary>
    private async Task<HashSet<(int PropertyId, int SetTemplateId)>> LoadOnSetAsync(int setId,
        IReadOnlyCollection<int> propertyIds, CancellationToken ct)
    {
        if (await RolloutIdAsync(setId, ct).ConfigureAwait(false) is not { } rolloutId)
        {
            return [];
        }

        return (await LiveElements(rolloutId)
                .Where(x => propertyIds.Contains(x.PropertyId) && x.LocationKey == 0)
                .Select(x => new { x.PropertyId, x.ControlSetTemplateId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.PropertyId, x.ControlSetTemplateId)).ToHashSet();
    }

    /// <summary>The element rows of the retired general Fodersystem: still in the set, no longer offered.</summary>
    private async Task<HashSet<int>> RetiredRowIdsAsync(IEnumerable<ElementRow> rows, CancellationToken ct)
    {
        var legacy = (await db.ControlTemplates.AsNoTracking()
            .Where(x => x.SourceKey == LegacyFeedSystemKey).Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
        return rows.Where(x => legacy.Contains(x.TemplateId)).Select(x => x.SetTemplateId).ToHashSet();
    }

    // ------------------------------------------------------------------ step 1

    /// <summary>
    /// "Næste": checks every choice first, then writes the tank edits and, under the tenant's Miljøtilsyn lock and in
    /// one transaction, the Miljøtilsyn rollout (made on first use, never run here), the properties in it and their
    /// element rows. A removed element row is revived, never inserted twice.
    /// </summary>
    public async Task<OperationResult> SaveSetupAsync(MiljoetilsynSetupSaveModel model, CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var wanted = (model.Properties ?? []).GroupBy(x => x.PropertyId).Select(g => g.Last()).ToList();
        await RequirePropertiesAsync(wanted.Select(x => x.PropertyId).ToList(), ct).ConfigureAwait(false);
        var elementRows = await ElementRowsAsync(set.Id, ct).ConfigureAwait(false);
        var allowed = elementRows.Select(x => x.SetTemplateId).ToHashSet();
        var retired = await RetiredRowIdsAsync(elementRows, ct).ConfigureAwait(false);
        if (wanted.Any(p => (p.ElementIds ?? []).Any(id => !allowed.Contains(id))))
        {
            throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.ElementInvalid);
        }

        // Every tank edit is checked before the first is written.
        var edits = new List<(PropertyLocation Area, MiljoetilsynTankSave Edit)>();
        foreach (var property in wanted)
        {
            foreach (var edit in property.Tanks ?? [])
            {
                var (tank, area) = await LiveTankAsync(edit.Id, ct).ConfigureAwait(false);
                if (area.PropertyId != property.PropertyId)
                {
                    throw ComplianceRequestException.NotFound(MiljoetilsynErrors.TankNotFound);
                }

                await RequireEditableAsync(tank, area, edit, ct).ConfigureAwait(false);
                edits.Add((area, edit));
            }
        }

        foreach (var (area, edit) in edits)
        {
            await WriteTankAsync(area, edit, ct).ConfigureAwait(false);
        }

        await UnderLockAsync(async () =>
        {
            var rolloutId = await RolloutIdAsync(set.Id, ct).ConfigureAwait(false)
                            ?? await CreateRolloutAsync(set).ConfigureAwait(false);
            foreach (var property in wanted)
            {
                await EnsureInRolloutAsync(rolloutId, property.PropertyId, ct).ConfigureAwait(false);
                await WriteElementsAsync(rolloutId, property.PropertyId, (property.ElementIds ?? []).ToHashSet(),
                    allowed, retired, ct).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    // ------------------------------------------------------------------ tanks

    /// <summary>
    /// "Tilføj beholder": a new top-level outdoor area with the Compliance module row (through the shared areas, so the
    /// name is unique on the property and Områder shows it) and its tank row. An outdoor area of that name without the
    /// Compliance module (another module's) becomes the tank; any other area of that name is the name taken.
    /// </summary>
    public async Task<OperationDataResult<int>> CreateTankAsync(int propertyId, MiljoetilsynTankCreateModel model,
        CancellationToken ct = default)
    {
        await RequireSetAsync(ct).ConfigureAwait(false);
        await RequirePropertiesAsync([propertyId], ct).ConfigureAwait(false);
        var name = model.Name?.Trim() ?? string.Empty;
        if (await SharedAreaStore.FindSiblingAsync(db, propertyId, null, name, null, ct).ConfigureAwait(false)
                is { } sibling
            && (sibling.Kind != PropertyLocationKind.Outdoor
                || await db.PropertyLocationModules.AnyAsync(x => x.PropertyLocationId == sibling.Id
                    && x.Module == LocationModule.Compliance && x.WorkflowState != Removed, ct).ConfigureAwait(false)))
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameTaken);
        }

        var created = await shared.CreateAsync(propertyId, new SharedLocationCreateModel
        {
            Kind = PropertyLocationKind.Outdoor, Name = name, Modules = [LocationModule.Compliance]
        }, ct).ConfigureAwait(false);
        var areaId = created.Model;

        // One row per area, removed rows included: a removed row is revived.
        var tank = await db.PropertyTanks.FirstOrDefaultAsync(x => x.PropertyLocationId == areaId, ct)
            .ConfigureAwait(false);
        if (tank == null)
        {
            await new PropertyTank { PropertyLocationId = areaId, IsOpen = model.IsOpen, HasAlarm = model.HasAlarm }
                .Create(db).ConfigureAwait(false);
        }
        else
        {
            tank.IsOpen = model.IsOpen;
            tank.HasAlarm = model.HasAlarm;
            tank.ClosedReason = null;
            tank.WorkflowState = Constants.WorkflowStates.Created;
            await tank.Update(db).ConfigureAwait(false);
        }

        return new OperationDataResult<int>(true, areaId);
    }

    /// <summary>Name, Åben / Lukket and alarm of an open tank. The type of a tank that has had a control is locked.</summary>
    public async Task<OperationResult> UpdateTankAsync(int id, MiljoetilsynTankSave model, CancellationToken ct = default)
    {
        await RequireSetAsync(ct).ConfigureAwait(false);
        var (tank, area) = await LiveTankAsync(id, ct).ConfigureAwait(false);
        await RequireEditableAsync(tank, area, model, ct).ConfigureAwait(false);
        await WriteTankAsync(area, model, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// "Nedlæg": the area and its controls are closed now (rounds and reports kept) through the shared areas' Afslut,
    /// and the reason is stored on the tank. A refusal of the close (an open Halebid outbreak, placed chemicals)
    /// leaves the tank open.
    /// </summary>
    public async Task<OperationResult> CloseTankAsync(int id, MiljoetilsynTankCloseModel model,
        CancellationToken ct = default)
    {
        await RequireSetAsync(ct).ConfigureAwait(false);
        var reason = string.IsNullOrWhiteSpace(model.Reason) ? null : model.Reason.Trim();
        if (reason?.Length > MaxReasonLength)
        {
            throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.ReasonTooLong);
        }

        await LiveTankAsync(id, ct).ConfigureAwait(false);
        await shared.CloseAsync(id, closeControls: true, ct).ConfigureAwait(false);
        await SetClosedReasonAsync(id, reason, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>"Genopret": the shared areas' Genåbn. The next Miljøtilsyn run makes a new control (E4).</summary>
    public async Task<OperationResult> ReopenTankAsync(int id, CancellationToken ct = default)
    {
        await RequireSetAsync(ct).ConfigureAwait(false);
        await LiveTankAsync(id, ct).ConfigureAwait(false);
        await shared.ReopenAsync(id, ct).ConfigureAwait(false);
        await SetClosedReasonAsync(id, null, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>Stores the reason on the tank row, read again after the shared areas' write (see WriteTankAsync).</summary>
    private async Task SetClosedReasonAsync(int id, string? reason, CancellationToken ct)
    {
        var tank = await LiveTankRowAsync(id, ct).ConfigureAwait(false);
        if (tank.ClosedReason == reason)
        {
            return;
        }

        tank.ClosedReason = reason;
        await tank.Update(db).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ reads

    /// <summary>The SourceKey of the general Fodersystem template, which step 1 no longer offers.</summary>
    private const string LegacyFeedSystemKey = "fodersystem";

    internal sealed record ElementGroup(string Name, int SortOrder, bool IsControlPlan, bool IsTechnology);

    internal sealed record ElementRow(int SetTemplateId, int TemplateId, ElementGroup Group, ControlAppliesTo AppliesTo);

    private sealed class TankPair
    {
        public PropertyTank Tank { get; init; } = null!;
        public PropertyLocation Area { get; init; } = null!;
    }

    private Task<ControlSet?> SetAsync(CancellationToken ct) =>
        db.ControlSets.AsNoTracking()
            .Where(x => x.IsLocked && x.SourceKey == SetSourceKey && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(ct);

    private async Task<ControlSet> RequireSetAsync(CancellationToken ct) =>
        await SetAsync(ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(MiljoetilsynErrors.SetNotPublished);

    /// <summary>The Miljøtilsyn setup: the newest live rollout of the set (one per set from E2 on).</summary>
    private async Task<int?> RolloutIdAsync(int setId, CancellationToken ct) =>
        await db.ControlRollouts.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed)
            .OrderByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

    private IQueryable<ControlSetupElement> LiveElements(int rolloutId) =>
        db.ControlSetupElements.AsNoTracking().Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed);

    /// <summary>The live properties by id, with their names; 404 when one is missing.</summary>
    private async Task<Dictionary<int, string>> RequirePropertiesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var found = await db.Properties.AsNoTracking()
            .Where(x => wanted.Contains(x.Id) && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? string.Empty, ct).ConfigureAwait(false);
        if (wanted.Count == 0 || found.Count != wanted.Count)
        {
            throw ComplianceRequestException.NotFound(MiljoetilsynErrors.PropertyNotFound);
        }

        return found;
    }

    /// <summary>
    /// The set rows that are elements (every row but the tank rows), in set order, each with its group: the folder
    /// right below the locked Miljøtilsyn folder that holds its template (Kontrolplan, Miljøteknologi, …).
    /// </summary>
    private Task<List<ElementRow>> ElementRowsAsync(int setId, CancellationToken ct) => ReadElementRowsAsync(db, setId, ct);

    /// <summary>The element rows of the set, as <see cref="ElementRowsAsync"/>; the Miljøtilsyn run (E4) reads them too.</summary>
    internal static async Task<List<ElementRow>> ReadElementRowsAsync(BackendConfigurationPnDbContext db, int setId,
        CancellationToken ct)
    {
        var rows = await (from row in db.ControlSetTemplates.AsNoTracking()
                          join template in db.ControlTemplates on row.ControlTemplateId equals template.Id
                          where row.ControlSetId == setId && row.WorkflowState != Removed
                                && !TankRows.Contains(row.AppliesTo)
                          orderby row.SortOrder, row.Id
                          select new { row.Id, TemplateId = template.Id, template.ControlFolderId, row.AppliesTo })
            .ToListAsync(ct).ConfigureAwait(false);
        var folders = await db.ControlFolders.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ParentId, x.Name, x.SortOrder, x.SourceKey, x.IsLocked })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var root = folders.Values.FirstOrDefault(x => x.IsLocked && x.SourceKey == SetSourceKey);
        var other = new ElementGroup(root?.Name ?? "Miljøtilsyn", int.MaxValue, false, false);
        var groups = new Dictionary<int, ElementGroup>();

        ElementGroup GroupOf(int? folderId)
        {
            var seen = new HashSet<int>();
            while (folderId is { } id && folders.TryGetValue(id, out var folder) && seen.Add(id))
            {
                if (root != null && folder.ParentId == root.Id)
                {
                    if (!groups.TryGetValue(folder.Id, out var group))
                    {
                        group = new ElementGroup(folder.Name, folder.SortOrder,
                            folder.SourceKey == "kontrolplan" || DanishNames.Equals(folder.Name, "Kontrolplan"),
                            folder.SourceKey == "miljoeteknologi" || DanishNames.Equals(folder.Name, "Miljøteknologi"));
                        groups[folder.Id] = group;
                    }

                    return group;
                }

                folderId = folder.ParentId;
            }

            return other;
        }

        return rows.Select(x => new ElementRow(x.Id, x.TemplateId, GroupOf(x.ControlFolderId), x.AppliesTo)).ToList();
    }

    private async Task<Dictionary<int, string>> DanishTemplateNamesAsync(IReadOnlyCollection<int> templateIds,
        CancellationToken ct)
    {
        var forms = await db.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id))
            .Select(x => new { x.Id, x.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (forms.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var formIds = forms.Select(x => x.CheckListId).ToList();
        var texts = (await (from t in sdk.CheckListTranslations.AsNoTracking()
                            join l in sdk.Languages on t.LanguageId equals l.Id
                            where formIds.Contains(t.CheckListId) && l.LanguageCode == "da" && t.WorkflowState != Removed
                            orderby t.Id
                            select new { t.CheckListId, t.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.CheckListId)
            .ToDictionary(g => g.Key, g => g.First().Text ?? string.Empty);
        return forms.ToDictionary(x => x.Id, x => texts.GetValueOrDefault(x.CheckListId, string.Empty));
    }

    /// <summary>The live tanks: a live tank row on a live outdoor area that has a live Compliance module row.</summary>
    private IQueryable<TankPair> LiveTanks() =>
        from tank in db.PropertyTanks
        join area in db.PropertyLocations on tank.PropertyLocationId equals area.Id
        where tank.WorkflowState != Removed && area.WorkflowState != Removed
              && area.Kind == PropertyLocationKind.Outdoor
              && area.Modules.Any(m => m.Module == LocationModule.Compliance && m.WorkflowState != Removed)
        select new TankPair { Tank = tank, Area = area };

    private async Task<Dictionary<int, int>> OpenTankCountsAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct) =>
        await LiveTanks().AsNoTracking()
            .Where(x => propertyIds.Contains(x.Area.PropertyId) && x.Area.ClosedAt == null)
            .GroupBy(x => x.Area.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, ct).ConfigureAwait(false);

    private async Task<List<(int PropertyId, MiljoetilsynTank Tank)>> TanksAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct)
    {
        var tanks = await LiveTanks().AsNoTracking()
            .Where(x => propertyIds.Contains(x.Area.PropertyId))
            .Select(x => new
            {
                x.Area.PropertyId, x.Area.Id, x.Area.Name, x.Area.SortOrder, x.Area.ClosedAt, x.Tank.IsOpen,
                x.Tank.HasAlarm, x.Tank.ClosedReason
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = tanks.Select(x => x.Id).ToList();
        var withControls = (await db.ControlTaskLinks.AsNoTracking()
                .Where(x => x.PropertyLocationId != null && ids.Contains(x.PropertyLocationId.Value)
                            && x.WorkflowState != Removed)
                .Select(x => x.PropertyLocationId!.Value)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        return tanks
            .OrderBy(x => x.ClosedAt != null).ThenBy(x => x.SortOrder).ThenBy(x => x.Name, DanishNames).ThenBy(x => x.Id)
            .Select(x => (x.PropertyId, new MiljoetilsynTank
            {
                Id = x.Id, Name = x.Name, IsOpen = x.IsOpen, HasAlarm = x.HasAlarm, ClosedAt = x.ClosedAt,
                ClosedReason = x.ClosedReason, HasHadControl = withControls.Contains(x.Id)
            }))
            .ToList();
    }

    /// <summary>
    /// The old tanks (R3 A): the live rules of a Type2 area ("03. Flydelag") with a running task (a live planning with
    /// status on), named by their first live translation, with the rule's type and alarm. Read only.
    /// </summary>
    private async Task<Dictionary<int, List<MiljoetilsynOldTank>>> OldTanksAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct)
    {
        var rules = await (from rule in db.AreaRules.AsNoTracking()
                           join area in db.Areas on rule.AreaId equals area.Id
                           where propertyIds.Contains(rule.PropertyId) && rule.WorkflowState != Removed
                                 && area.Type == AreaTypesEnum.Type2
                                 && rule.AreaRulesPlannings.Any(p => p.WorkflowState != Removed && p.Status)
                           orderby rule.Id
                           select new
                           {
                               rule.PropertyId, rule.Type, rule.Alarm,
                               Name = rule.AreaRuleTranslations
                                   .Where(t => t.WorkflowState != Removed && t.Name != null && t.Name != "")
                                   .OrderBy(t => t.LanguageId)
                                   .Select(t => t.Name)
                                   .FirstOrDefault()
                           })
            .ToListAsync(ct).ConfigureAwait(false);
        return rules.Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.PropertyId)
            .ToDictionary(g => g.Key, g => g.Select(x => new MiljoetilsynOldTank
            {
                Name = x.Name!.Trim(),
                IsOpen = x.Type switch { AreaRuleT2TypesEnum.Open => true, AreaRuleT2TypesEnum.Closed => false, _ => null },
                HasAlarm = x.Alarm switch { AreaRuleT2AlarmsEnum.Yes => true, AreaRuleT2AlarmsEnum.No => false, _ => null }
            }).ToList());
    }

    /// <summary>A live tank (tracked) and its area, closed or open; 404 otherwise.</summary>
    private async Task<(PropertyTank Tank, PropertyLocation Area)> LiveTankAsync(int id, CancellationToken ct)
    {
        var found = await LiveTanks().Where(x => x.Area.Id == id).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                    ?? throw ComplianceRequestException.NotFound(MiljoetilsynErrors.TankNotFound);
        return (found.Tank, found.Area);
    }

    // ------------------------------------------------------------------ writes

    /// <summary>A closed tank is not edited (Genopret first); the type of a tank that has had a control is locked.</summary>
    private async Task RequireEditableAsync(PropertyTank tank, PropertyLocation area, MiljoetilsynTankSave edit,
        CancellationToken ct)
    {
        if (area.ClosedAt != null)
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.AreaClosed);
        }

        var typeChanged = tank.IsOpen != edit.IsOpen || tank.HasAlarm != edit.HasAlarm;
        if (typeChanged && await db.ControlTaskLinks.AnyAsync(x => x.PropertyLocationId == area.Id
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.TankTypeLocked);
        }
    }

    private async Task WriteTankAsync(PropertyLocation area, MiljoetilsynTankSave edit,
        CancellationToken ct)
    {
        var name = edit.Name?.Trim() ?? string.Empty;
        if (name != area.Name)
        {
            var renamed = await shared.UpdateAsync(area.Id, new PropertyLocationUpdateModel
            {
                ParentId = area.ParentId, Name = name, SortOrder = area.SortOrder
            }, ct).ConfigureAwait(false);
            if (!renamed.Success)
            {
                throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameInvalid);
            }
        }

        // Read again: a shared-area write (this rename, or another tank's in the same save) clears the change
        // tracker, so the tank read before it is no longer tracked and its change would be lost.
        var current = await LiveTankRowAsync(area.Id, ct).ConfigureAwait(false);
        if (current.IsOpen == edit.IsOpen && current.HasAlarm == edit.HasAlarm)
        {
            return;
        }

        current.IsOpen = edit.IsOpen;
        current.HasAlarm = edit.HasAlarm;
        await current.Update(db).ConfigureAwait(false);
    }

    private Task<PropertyTank> LiveTankRowAsync(int areaId, CancellationToken ct) =>
        db.PropertyTanks.SingleAsync(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed, ct);

    /// <summary>
    /// The Miljøtilsyn rollout, named after the set: today and group 0 as defaults (the columns are not nullable), and
    /// the start hour and duration of a new rollout. It is never run here.
    /// </summary>
    private async Task<int> CreateRolloutAsync(ControlSet set)
    {
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = set.Name, DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 0,
            StartHour = 7, Duration = 1
        };
        await rollout.Create(db).ConfigureAwait(false);
        return rollout.Id;
    }

    /// <summary>The key (rollout, property) is unique in any state: a property that was removed comes back.</summary>
    private async Task EnsureInRolloutAsync(int rolloutId, int propertyId, CancellationToken ct)
    {
        var row = await db.ControlRolloutProperties
            .FirstOrDefaultAsync(x => x.ControlRolloutId == rolloutId && x.PropertyId == propertyId, ct)
            .ConfigureAwait(false);
        if (row == null)
        {
            await new ControlRolloutProperty { ControlRolloutId = rolloutId, PropertyId = propertyId }
                .Create(db).ConfigureAwait(false);
        }
        else if (row.WorkflowState == Removed)
        {
            row.WorkflowState = Constants.WorkflowStates.Created;
            await row.Update(db).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The property's elements (place 0) of the element rows: the wanted ones live, the others removed. A row never
    /// ticked is written removed as well, so every property saved in step 1 has its rows: they mark it as set up in the
    /// steps, which the Miljøtilsyn build goes by (E4); the retired Fodersystem row is left out unless it exists.
    /// </summary>
    private async Task WriteElementsAsync(int rolloutId, int propertyId, IReadOnlySet<int> wanted,
        IReadOnlySet<int> elementRows, IReadOnlySet<int> retired, CancellationToken ct)
    {
        var existing = await db.ControlSetupElements
            .Where(x => x.ControlRolloutId == rolloutId && x.PropertyId == propertyId && x.LocationKey == 0)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var setTemplateId in wanted)
        {
            var row = existing.FirstOrDefault(x => x.ControlSetTemplateId == setTemplateId);
            if (row == null)
            {
                await new ControlSetupElement
                {
                    ControlRolloutId = rolloutId, PropertyId = propertyId, ControlSetTemplateId = setTemplateId,
                    LocationKey = 0
                }.Create(db).ConfigureAwait(false);
            }
            else if (row.WorkflowState == Removed)
            {
                row.WorkflowState = Constants.WorkflowStates.Created;
                await row.Update(db).ConfigureAwait(false);
            }
        }

        foreach (var setTemplateId in elementRows.Where(id => !wanted.Contains(id)))
        {
            var row = existing.FirstOrDefault(x => x.ControlSetTemplateId == setTemplateId);
            if (row == null && retired.Contains(setTemplateId))
            {
                continue; // the retired Fodersystem is never written for a property that did not have it
            }

            if (row == null)
            {
                // Written removed, so the property counts as set up in the steps (E4).
                row = new ControlSetupElement
                {
                    ControlRolloutId = rolloutId, PropertyId = propertyId, ControlSetTemplateId = setTemplateId,
                    LocationKey = 0
                };
                await row.Create(db).ConfigureAwait(false);
                await row.Delete(db).ConfigureAwait(false);
            }
            else if (row.WorkflowState != Removed)
            {
                await row.Delete(db).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// <paramref name="work"/> in one transaction under the tenant's Miljøtilsyn lock, so two saves never make two
    /// rollouts; 409 when the lock is not had in time.
    /// </summary>
    private async Task UnderLockAsync(Func<Task> work, CancellationToken ct)
    {
        var database = await ComplianceNamedLocks.DatabaseNameAsync(db, ct).ConfigureAwait(false);
        var lockName = ComplianceNamedLocks.MiljoetilsynLockNameFor(database);
        var taken = await ComplianceNamedLocks.WithNamedLockAsync(db, lockName, LockTimeoutSeconds,
            () => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await work().ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }), ct).ConfigureAwait(false);
        if (!taken)
        {
            throw ComplianceRequestException.Conflict(MiljoetilsynErrors.Busy);
        }
    }
}
