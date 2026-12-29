#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceWorkerGroups;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// The Miljøtilsyn branch (E4, spec section 6, "How the desired controls are built for the Miljøtilsyn rollout"):
/// <list type="bullet">
/// <item>An element row makes its controls only where step 1 ticked it (the element row, place 0, is live): one on the
/// property, or one per place of its kind, or (<see cref="ControlAppliesTo.EachSelectedStable"/>) one per open stall
/// section ticked in step 2.</item>
/// <item>A tank row makes one control per open tank of its kind; every tank control shares the slot of the first tank
/// row, so a tank whose type changes keeps its control and gets the other form.</item>
/// <item>The form is the property's choice, else the choice for all, else the row's own; "Ingen skabelon" at either
/// level makes nothing. The link is keyed on the row's own template, so a changed choice is a form change.</item>
/// <item>No planned start date; the group is "Miljøteam" where exactly one group of that name has members on the
/// property, else none (unassigned).</item>
/// </list>
/// The Danish name follows Skallen ("Kontrol af vandsystem", "Drift af gyllekøling", "Gylleudslusning: Afsnit 1",
/// "Kontrol af gyllebeholder Nord"); other languages keep "‹template› – ‹place›".
/// </summary>
internal sealed partial class ControlDesiredStateBuilder
{
    private static readonly CultureInfo Danish = new("da-DK");

    /// <summary>
    /// The set version a plain Miljøtilsyn run builds (a property not set up in the steps): its rows, and rows published
    /// before <c>AddedInVersion</c> existed. A plain run has never built a later row, so a re-run adds none by itself.
    /// </summary>
    internal const int PlainRunVersion = 1;

    private Task<bool> IsMiljoetilsynAsync(ControlRollout rollout, CancellationToken ct) =>
        dbContext.ControlSets.AsNoTracking().AnyAsync(x => x.Id == rollout.ControlSetId && x.IsLocked
            && x.SourceKey == MiljoetilsynSetupService.SetSourceKey && x.WorkflowState != Removed, ct);

    /// <summary>
    /// The property was saved in step 1: it has element rows in the rollout, in any state (step 1 writes the ones not
    /// ticked removed). A property put into the rollout another way keeps the general build of the
    /// <see cref="PlainRunVersion"/> rows, so nothing changes for it.
    /// </summary>
    private Task<bool> IsSetUpInStepsAsync(ControlRollout rollout, int propertyId, CancellationToken ct) =>
        dbContext.ControlSetupElements.AsNoTracking()
            .AnyAsync(x => x.ControlRolloutId == rollout.Id && x.PropertyId == propertyId, ct);

    private sealed record Wanted(int SlotTemplateId, int FormTemplateId, PropertyLocation? Place, string DanishPattern,
        ControlRhythmFallback Fallback);

    private sealed record ControlRhythmFallback(int? RepeatType, int? RepeatEvery);

    private async Task<IReadOnlyList<DesiredControl>> BuildMiljoetilsynAsync(ControlRollout rollout, int propertyId,
        CancellationToken ct)
    {
        var rows = await (from row in dbContext.ControlSetTemplates.AsNoTracking()
                          join template in dbContext.ControlTemplates.AsNoTracking()
                              on row.ControlTemplateId equals template.Id
                          where row.ControlSetId == rollout.ControlSetId && row.WorkflowState != Removed
                                && template.WorkflowState != Removed
                                && template.Type == ControlTemplateType.ScheduledControl
                          orderby row.SortOrder, row.Id
                          select new
                          {
                              row.Id, row.ControlTemplateId, row.AppliesTo, row.FallbackRepeatType,
                              row.FallbackRepeatEvery
                          })
            .ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return [];
        }

        var plan = await PlanOfAsync(dbContext, rollout.Id, ct).ConfigureAwait(false);
        var elements = await dbContext.ControlSetupElements.AsNoTracking()
            .Where(x => x.ControlRolloutId == rollout.Id && x.PropertyId == propertyId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        var groupOf = (await MiljoetilsynSetupService.ReadElementRowsAsync(dbContext, rollout.ControlSetId, ct)
                .ConfigureAwait(false))
            .ToDictionary(x => x.SetTemplateId, x => x.Group);
        var tankRows = rows.Where(x => MiljoetilsynSetupService.TankRows.Contains(x.AppliesTo)).ToList();
        var tankSlot = tankRows.FirstOrDefault()?.ControlTemplateId ?? 0;
        var locations = new ComplianceLocationService(dbContext);
        var placesOf = new Dictionary<PropertyLocationKind, IReadOnlyList<PropertyLocation>>();

        var wanted = new List<Wanted>();
        List<OpenTank>? tanks = null;
        foreach (var row in rows)
        {
            var fallback = new ControlRhythmFallback(row.FallbackRepeatType, row.FallbackRepeatEvery);
            if (MiljoetilsynSetupService.TankRows.Contains(row.AppliesTo))
            {
                tanks ??= await OpenTanksAsync(propertyId, ct).ConfigureAwait(false);
                foreach (var tank in tanks)
                {
                    if (MiljoetilsynSetupService.TankKind(tank.IsOpen, tank.HasAlarm) == row.AppliesTo)
                    {
                        wanted.Add(new Wanted(tankSlot, row.ControlTemplateId, tank.Area, TankName(tank.Area.Name),
                            fallback));
                    }
                }

                continue;
            }

            var element = elements.FirstOrDefault(x => x.ControlSetTemplateId == row.Id && x.LocationKey == 0);
            if (element == null)
            {
                continue;
            }

            var choice = plan.GetValueOrDefault(row.Id);
            if (element.NoTemplate || element.ControlTemplateId == null && choice?.NoTemplate == true)
            {
                continue;
            }

            var form = element.ControlTemplateId ?? choice?.ControlTemplateId ?? row.ControlTemplateId;
            var group = groupOf.GetValueOrDefault(row.Id);
            IReadOnlyList<PropertyLocation?> places = [null];
            if (row.AppliesTo == ControlAppliesTo.EachSelectedStable)
            {
                var ticked = elements.Where(x => x.ControlSetTemplateId == row.Id && x.LocationKey != 0)
                    .Select(x => x.LocationKey).ToHashSet();
                places = (await StablesAsync(placesOf, locations, propertyId, ct).ConfigureAwait(false))
                    .Where(x => ticked.Contains(x.Id)).ToList();
            }
            else if (KindOf(row.AppliesTo) is { } kind)
            {
                if (!placesOf.TryGetValue(kind, out var found))
                {
                    found = await locations.GetComplianceLocationsAsync(propertyId, kind, ct).ConfigureAwait(false);
                    placesOf[kind] = found;
                }

                places = found;
            }

            foreach (var place in places)
            {
                var pattern = DanishPattern(row.AppliesTo == ControlAppliesTo.EachSelectedStable, group, place);
                wanted.Add(new Wanted(row.ControlTemplateId, form, place, pattern, fallback));
            }
        }

        if (wanted.Count == 0)
        {
            return [];
        }

        // The chosen forms that are no longer live scheduled checklists fall back to the row's own.
        var templateIds = wanted.SelectMany(x => new[] { x.SlotTemplateId, x.FormTemplateId }).Distinct().ToList();
        var checkLists = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id) && x.WorkflowState != Removed
                        && x.Type == ControlTemplateType.ScheduledControl)
            .ToDictionaryAsync(x => x.Id, x => x.CheckListId, ct).ConfigureAwait(false);
        var facts = await TemplateFactsAsync(checkLists.Select(x => (x.Key, x.Value)).ToList(), ct).ConfigureAwait(false);
        var workerTagId = await MiljoeteamGroupAsync(propertyId, ct).ConfigureAwait(false);

        var desired = new List<DesiredControl>();
        foreach (var item in wanted)
        {
            if (!facts.TryGetValue(item.SlotTemplateId, out var slot))
            {
                continue;
            }

            var formId = checkLists.ContainsKey(item.FormTemplateId) ? item.FormTemplateId : item.SlotTemplateId;
            var form = facts[formId];
            var rhythm = ControlRhythmCalculator.Compute(form.Fields, item.Fallback.RepeatType, item.Fallback.RepeatEvery);
            var slotDanish = slot.Names.FirstOrDefault(x => x.LanguageId == slot.DanishLanguageId).Name ?? string.Empty;
            var danish = ControlNames.Build([(slot.DanishLanguageId,
                string.Format(item.DanishPattern, slotDanish, LowerFirst(slotDanish)))], null)[0].Name;
            var names = ControlNames.Build(slot.Names, item.Place?.Name)
                .Select(x =>
                {
                    if (x.LanguageId == slot.DanishLanguageId)
                    {
                        x.Name = danish;
                    }

                    return x;
                })
                .ToList();
            var ownPointsDanish = ControlNames.Build([(slot.DanishLanguageId, danish)], null,
                ControlNames.OwnPointsSuffix)[0].Name;
            desired.Add(new DesiredControl(propertyId, item.SlotTemplateId, item.Place?.Id, item.Place?.Id ?? 0,
                ControlTaskPart.Main, checkLists[formId], names, danish, rhythm.Rhythm, rhythm.SkipReason, workerTagId,
                ownPointsDanish));
        }

        return desired;
    }

    /// <summary>
    /// The Danish name's pattern ({0} the checklist's name, {1} it lower-first): "‹opgave›: ‹afsnit›" per section,
    /// "Kontrol af …" in Kontrolplan, "Drift af …" in Miljøteknologi, then " – ‹sted›" for a place.
    /// </summary>
    private static string DanishPattern(bool perSection, MiljoetilsynSetupService.ElementGroup? group, PropertyLocation? place)
    {
        if (perSection)
        {
            return "{0}: " + Literal(place!.Name);
        }

        string head;
        if (group?.IsControlPlan == true)
        {
            head = "Kontrol af {1}";
        }
        else if (group?.IsTechnology == true)
        {
            head = "Drift af {1}";
        }
        else
        {
            head = "{0}";
        }

        return place == null ? head : head + " – " + Literal(place.Name);
    }

    /// <summary>"Kontrol af gyllebeholder ‹navn›"; a name that already says "Gyllebeholder …" is not said twice.</summary>
    private static string TankName(string? name)
    {
        var trimmed = Literal((name ?? string.Empty).Trim());
        return trimmed.StartsWith("gyllebeholder", StringComparison.OrdinalIgnoreCase)
            ? "Kontrol af " + LowerFirst(trimmed)
            : "Kontrol af gyllebeholder " + trimmed;
    }

    /// <summary>A place's name as literal text in a name pattern.</summary>
    private static string Literal(string? text) => (text ?? string.Empty).Replace("{", "{{").Replace("}", "}}");

    private static string LowerFirst(string text) =>
        text.Length == 0 ? text : char.ToLower(text[0], Danish) + text[1..];

    private sealed record OpenTank(PropertyLocation Area, bool IsOpen, bool HasAlarm);

    /// <summary>The property's open tanks: a live tank row on an open outdoor area with the Compliance module.</summary>
    private async Task<List<OpenTank>> OpenTanksAsync(int propertyId, CancellationToken ct) =>
        (await (from tank in dbContext.PropertyTanks.AsNoTracking()
                                join area in SharedAreaStore.LiveAndOpen(dbContext, propertyId, LocationModule.Compliance)
                                        .AsNoTracking()
                                    on tank.PropertyLocationId equals area.Id
                                where tank.WorkflowState != Removed && area.Kind == PropertyLocationKind.Outdoor
                                orderby area.SortOrder, area.Name, area.Id
                                select new { area, tank.IsOpen, tank.HasAlarm })
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => new OpenTank(x.area, x.IsOpen, x.HasAlarm))
            .ToList();

    private static async Task<IReadOnlyList<PropertyLocation>> StablesAsync(
        Dictionary<PropertyLocationKind, IReadOnlyList<PropertyLocation>> placesOf, ComplianceLocationService locations,
        int propertyId, CancellationToken ct)
    {
        if (!placesOf.TryGetValue(PropertyLocationKind.Stable, out var found))
        {
            found = await locations.GetComplianceLocationsAsync(propertyId, PropertyLocationKind.Stable, ct)
                .ConfigureAwait(false);
            placesOf[PropertyLocationKind.Stable] = found;
        }

        return found;
    }

    /// <summary>"Miljøteam" (trimmed, case ignored) when exactly one such group has a live member on the property, else 0.</summary>
    private async Task<int> MiljoeteamGroupAsync(int propertyId, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var tags = (await sdk.Tags.AsNoTracking()
                .Where(x => x.WorkflowState != Removed)
                .Select(x => new { x.Id, x.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => WorkerGroupNames.Same(x.Name, WorkerGroupNames.Miljoeteam))
            .Select(x => x.Id)
            .ToList();
        var withMembers = new List<int>();
        foreach (var tagId in tags)
        {
            if ((await membership.GetLiveMemberSiteIdsOnPropertyAsync([tagId], propertyId, ct).ConfigureAwait(false))
                .Count > 0)
            {
                withMembers.Add(tagId);
            }
        }

        return withMembers.Count == 1 ? withMembers[0] : 0;
    }
}
