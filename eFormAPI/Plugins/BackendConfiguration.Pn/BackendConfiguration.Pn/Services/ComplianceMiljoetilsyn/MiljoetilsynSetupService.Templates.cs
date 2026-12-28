#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <summary>
/// Step 3, "Tjeklister" (E4, spec section 6): a checklist per task for all properties
/// (<see cref="ControlRolloutTemplate.ControlTemplateId"/> or <see cref="ControlRolloutTemplate.NoTemplate"/>, null being
/// the set row's own) and, where one property differs ("Afviger"), on its element row
/// (<see cref="ControlSetupElement.ControlTemplateId"/> or <see cref="ControlSetupElement.NoTemplate"/>). A tank's
/// checklist is fixed by its type: the set row of that tank kind, never chosen here.
/// </summary>
public sealed partial class MiljoetilsynSetupService
{
    public async Task<OperationDataResult<MiljoetilsynTemplatesModel>> GetTemplatesAsync(
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var properties = await RequirePropertiesAsync(propertyIds, ct).ConfigureAwait(false);
        var rows = await ElementRowsAsync(set.Id, ct).ConfigureAwait(false);
        var tankRows = await TankRowsAsync(set.Id, ct).ConfigureAwait(false);
        var options = await ScheduledTemplateIdsAsync(ct).ConfigureAwait(false);
        var names = await DanishTemplateNamesAsync(
            options.Concat(rows.Select(x => x.TemplateId)).Concat(tankRows.Values).Distinct().ToList(), ct)
            .ConfigureAwait(false);
        var model = new MiljoetilsynTemplatesModel
        {
            Options = options.Select(id => new MiljoetilsynTemplateOption { Id = id, Name = names.GetValueOrDefault(id, string.Empty) })
                .OrderBy(x => x.Name, DanishNames).ThenBy(x => x.Id).ToList()
        };

        var ids = properties.Keys.ToList();
        var rolloutId = await RolloutIdAsync(set.Id, ct).ConfigureAwait(false);
        var elements = rolloutId is { } id
            ? await LiveElements(id).Where(x => ids.Contains(x.PropertyId)).ToListAsync(ct).ConfigureAwait(false)
            : [];
        var plan = rolloutId is { } planId
            ? await ControlDesiredStateBuilder.PlanOfAsync(db, planId, ct).ConfigureAwait(false)
            : new Dictionary<int, ControlRolloutTemplate>();
        var openSections = await SharedAreasOpenAsync(elements.Where(x => x.LocationKey != 0)
            .Select(x => x.LocationKey).Distinct().ToList(), ct).ConfigureAwait(false);

        var onAnywhere = elements.Where(x => x.LocationKey == 0).Select(x => x.ControlSetTemplateId).ToHashSet();
        model.Tasks = rows.Where(x => onAnywhere.Contains(x.SetTemplateId))
            .Select(x => new MiljoetilsynTaskTemplate
            {
                SetTemplateId = x.SetTemplateId, Name = names.GetValueOrDefault(x.TemplateId, string.Empty),
                OwnTemplateId = x.TemplateId, PerSection = x.AppliesTo == ControlAppliesTo.EachSelectedStable,
                ControlTemplateId = plan.GetValueOrDefault(x.SetTemplateId)?.ControlTemplateId,
                NoTemplate = plan.GetValueOrDefault(x.SetTemplateId)?.NoTemplate ?? false
            }).ToList();

        var sectionRows = rows.Where(x => x.AppliesTo == ControlAppliesTo.EachSelectedStable)
            .Select(x => x.SetTemplateId).ToHashSet();
        var tanks = (await TanksAsync(ids, ct).ConfigureAwait(false)).ToLookup(x => x.PropertyId, x => x.Tank);
        foreach (var propertyId in propertyIds.Distinct())
        {
            var own = elements.Where(x => x.PropertyId == propertyId).ToList();
            model.Properties.Add(new MiljoetilsynPropertyTemplates
            {
                PropertyId = propertyId,
                Name = properties[propertyId],
                Choices = rows.Select(r => own.FirstOrDefault(x => x.ControlSetTemplateId == r.SetTemplateId
                                                                   && x.LocationKey == 0))
                    .OfType<ControlSetupElement>()
                    .Select(x => new MiljoetilsynTemplateChoice
                    {
                        SetTemplateId = x.ControlSetTemplateId, ControlTemplateId = x.ControlTemplateId,
                        NoTemplate = x.NoTemplate
                    }).ToList(),
                SectionCount = own.Where(x => x.LocationKey != 0 && sectionRows.Contains(x.ControlSetTemplateId)
                                              && openSections.Contains(x.LocationKey)
                                              && own.Any(p => p.LocationKey == 0
                                                              && p.ControlSetTemplateId == x.ControlSetTemplateId))
                    .Select(x => x.LocationKey).Distinct().Count(),
                Tanks = tanks[propertyId].Where(t => t.ClosedAt == null)
                    .Select(t => new MiljoetilsynTankTemplate
                    {
                        Id = t.Id, Name = t.Name, IsOpen = t.IsOpen, HasAlarm = t.HasAlarm,
                        TemplateName = tankRows.TryGetValue(TankKind(t.IsOpen, t.HasAlarm), out var templateId)
                            ? names.GetValueOrDefault(templateId)
                            : null
                    }).ToList()
            });
        }

        return new OperationDataResult<MiljoetilsynTemplatesModel>(true, model);
    }

    /// <summary>
    /// "Gemmes som Miljøtilsyn": checks every choice, then under the tenant's Miljøtilsyn lock and in one transaction
    /// writes a plan row for every task of the set (the choice for all; untouched tasks keep theirs) and the per-property
    /// choices on the element rows. A tank task is refused: its checklist follows the tank's type. Answers the setup's
    /// id; the caller then runs it.
    /// </summary>
    public async Task<OperationDataResult<int>> SaveTemplatesAsync(MiljoetilsynTemplatesSaveModel model,
        CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var propertyIds = (model.PropertyIds ?? []).Concat((model.Properties ?? []).Select(x => x.PropertyId))
            .Distinct().ToList();
        await RequirePropertiesAsync(propertyIds, ct).ConfigureAwait(false);
        var rows = await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == set.Id && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ControlTemplateId, x.AppliesTo })
            .ToListAsync(ct).ConfigureAwait(false);
        var ownOf = rows.ToDictionary(x => x.Id, x => x.ControlTemplateId);
        var tankRowIds = rows.Where(x => TankRows.Contains(x.AppliesTo)).Select(x => x.Id).ToHashSet();
        var options = (await ScheduledTemplateIdsAsync(ct).ConfigureAwait(false)).ToHashSet();

        void Check(MiljoetilsynTemplateChoice choice)
        {
            if (!ownOf.ContainsKey(choice.SetTemplateId))
            {
                throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.ElementInvalid);
            }

            if (tankRowIds.Contains(choice.SetTemplateId))
            {
                throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.TankTemplateFixed);
            }

            if (choice.ControlTemplateId is { } templateId && !options.Contains(templateId))
            {
                throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.TemplateInvalid);
            }
        }

        var forAll = (model.ForAll ?? []).GroupBy(x => x.SetTemplateId).ToDictionary(g => g.Key, g => g.Last());
        foreach (var choice in forAll.Values)
        {
            Check(choice);
        }

        var perProperty = (model.Properties ?? []).GroupBy(x => x.PropertyId)
            .Select(g => (PropertyId: g.Key, Choices: g.Last().Choices ?? []))
            .ToList();
        foreach (var choice in perProperty.SelectMany(x => x.Choices))
        {
            Check(choice);
        }

        var rolloutId = 0;
        await UnderLockAsync(async () =>
        {
            rolloutId = await RolloutIdAsync(set.Id, ct).ConfigureAwait(false)
                        ?? await CreateRolloutAsync(set).ConfigureAwait(false);
            foreach (var propertyId in propertyIds)
            {
                await EnsureInRolloutAsync(rolloutId, propertyId, ct).ConfigureAwait(false);
            }

            var plan = await db.ControlRolloutTemplates.Where(x => x.ControlRolloutId == rolloutId)
                .ToDictionaryAsync(x => x.ControlSetTemplateId, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var existing = plan.GetValueOrDefault(row.Id);
                var choice = forAll.GetValueOrDefault(row.Id);
                // Null is the set row's own checklist, also when it is named.
                var templateId = choice?.ControlTemplateId == row.ControlTemplateId ? null : choice?.ControlTemplateId;
                if (existing == null)
                {
                    await new ControlRolloutTemplate
                    {
                        ControlRolloutId = rolloutId, ControlSetTemplateId = row.Id, ControlTemplateId = templateId,
                        NoTemplate = choice?.NoTemplate ?? false
                    }.Create(db).ConfigureAwait(false);
                    continue;
                }

                var revived = existing.WorkflowState == Removed;
                if (choice == null && !revived)
                {
                    continue;
                }

                if (choice != null)
                {
                    existing.ControlTemplateId = templateId;
                    existing.NoTemplate = choice.NoTemplate;
                }

                existing.WorkflowState = Constants.WorkflowStates.Created;
                await existing.Update(db).ConfigureAwait(false);
            }

            foreach (var (propertyId, choices) in perProperty)
            {
                var elements = await db.ControlSetupElements
                    .Where(x => x.ControlRolloutId == rolloutId && x.PropertyId == propertyId && x.LocationKey == 0
                                && x.WorkflowState != Removed)
                    .ToListAsync(ct).ConfigureAwait(false);
                foreach (var choice in choices.GroupBy(x => x.SetTemplateId).Select(g => g.Last()))
                {
                    var element = elements.FirstOrDefault(x => x.ControlSetTemplateId == choice.SetTemplateId)
                                  ?? throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.ElementInvalid);
                    if (element.ControlTemplateId == choice.ControlTemplateId && element.NoTemplate == choice.NoTemplate)
                    {
                        continue;
                    }

                    element.ControlTemplateId = choice.ControlTemplateId;
                    element.NoTemplate = choice.NoTemplate;
                    await element.Update(db).ConfigureAwait(false);
                }
            }
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, rolloutId);
    }

    /// <summary>The tank kind of a tank's type, as its set row carries it.</summary>
    internal static ControlAppliesTo TankKind(bool isOpen, bool hasAlarm) => (isOpen, hasAlarm) switch
    {
        (true, false) => ControlAppliesTo.EachOpenTank,
        (true, true) => ControlAppliesTo.EachOpenTankWithAlarm,
        (false, false) => ControlAppliesTo.EachClosedTank,
        _ => ControlAppliesTo.EachClosedTankWithAlarm
    };

    /// <summary>The template of the first live set row of each tank kind.</summary>
    private async Task<Dictionary<ControlAppliesTo, int>> TankRowsAsync(int setId, CancellationToken ct) =>
        (await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed && TankRows.Contains(x.AppliesTo))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new { x.AppliesTo, x.ControlTemplateId })
            .ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(x => x.AppliesTo)
        .ToDictionary(g => g.Key, g => g.First().ControlTemplateId);

    /// <summary>Every live scheduled checklist: the ones a task can use.</summary>
    private Task<List<int>> ScheduledTemplateIdsAsync(CancellationToken ct) =>
        db.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Type == ControlTemplateType.ScheduledControl)
            .Select(x => x.Id)
            .ToListAsync(ct);

    private async Task<HashSet<int>> SharedAreasOpenAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        (await db.PropertyLocations.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.WorkflowState != Removed && x.ClosedAt == null)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false))
        .ToHashSet();
}
