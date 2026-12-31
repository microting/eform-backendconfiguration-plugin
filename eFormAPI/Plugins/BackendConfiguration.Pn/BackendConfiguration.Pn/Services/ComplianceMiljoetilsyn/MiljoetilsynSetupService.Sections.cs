#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <summary>
/// Step 2, "Staldafsnit" (E4, spec section 6): the stall sections of the properties whose per-section task
/// (Gylleudslusning, a set row with <see cref="ControlAppliesTo.EachSelectedStable"/>) is ticked in step 1. A section is
/// an open stable with the Compliance module and no open stable inside it, made through the shared areas so Områder
/// shows it; it is on for the task while a live <see cref="ControlSetupElement"/> row with its id says so.
/// </summary>
public sealed partial class MiljoetilsynSetupService
{
    private const int MaxSectionsAtOnce = 50;
    private const int MaxNamedSectionsAtOnce = 100;

    public async Task<OperationDataResult<MiljoetilsynSectionsModel>> GetSectionsAsync(
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var properties = await RequirePropertiesAsync(propertyIds, ct).ConfigureAwait(false);
        var sectionRows = (await ElementRowsAsync(set.Id, ct).ConfigureAwait(false))
            .Where(x => x.AppliesTo == ControlAppliesTo.EachSelectedStable).ToList();
        var names = await DanishTemplateNamesAsync(sectionRows.Select(x => x.TemplateId).ToList(), ct)
            .ConfigureAwait(false);
        var model = new MiljoetilsynSectionsModel
        {
            SectionElements = sectionRows.Select(x => new MiljoetilsynElement
            {
                SetTemplateId = x.SetTemplateId, Name = names.GetValueOrDefault(x.TemplateId, string.Empty)
            }).ToList()
        };

        var rolloutId = await RolloutIdAsync(set.Id, ct).ConfigureAwait(false);
        var rowIds = sectionRows.Select(x => x.SetTemplateId).ToList();
        var ids = properties.Keys.ToList();
        var elements = rolloutId is { } id
            ? await LiveElements(id)
                .Where(x => ids.Contains(x.PropertyId) && rowIds.Contains(x.ControlSetTemplateId))
                .Select(x => new { x.PropertyId, x.ControlSetTemplateId, x.LocationKey })
                .ToListAsync(ct).ConfigureAwait(false)
            : [];
        foreach (var propertyId in propertyIds.Distinct())
        {
            var own = elements.Where(x => x.PropertyId == propertyId).ToList();
            if (!own.Any(x => x.LocationKey == 0))
            {
                model.Without.Add(properties[propertyId]);
                continue;
            }

            var stables = await StablesAsync(propertyId, ct).ConfigureAwait(false);
            var on = own.Where(x => x.LocationKey != 0).Select(x => x.LocationKey).ToHashSet();
            var withControls = await AreasWithControlsAsync(stables.Select(x => x.Id).ToList(), ct)
                .ConfigureAwait(false);
            model.Properties.Add(new MiljoetilsynPropertySections
            {
                PropertyId = propertyId,
                Name = properties[propertyId],
                Stables = stables.Where(x => x.Parent == null)
                    .Select(x => new MiljoetilsynStable { Id = x.Id, Name = x.Name }).ToList(),
                Sections = stables.Where(x => !x.HasChildStable)
                    .OrderBy(x => x.Parent?.SortOrder ?? x.SortOrder).ThenBy(x => x.Parent?.Id ?? x.Id)
                    .ThenBy(x => x.SortOrder).ThenBy(x => x.Id)
                    .Select(x => new MiljoetilsynSection
                    {
                        Id = x.Id, Name = x.Name, StableName = x.Parent?.Name, IsOn = on.Contains(x.Id),
                        HasHadControl = withControls.Contains(x.Id)
                    }).ToList()
            });
        }

        return new OperationDataResult<MiljoetilsynSectionsModel>(true, model);
    }

    /// <summary>
    /// "Opret flere": <see cref="MiljoetilsynSectionsCreateModel.Count"/> stables "‹Navn› N" in the chosen stable (or at
    /// the top), N going on after the highest number that name already has there, each written through the shared areas.
    /// With "Gylleudslusning: Ja" they get the per-section task at once. Answers the new ids.
    /// </summary>
    public async Task<OperationDataResult<List<int>>> CreateSectionsAsync(int propertyId,
        MiljoetilsynSectionsCreateModel model, CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        await RequirePropertiesAsync([propertyId], ct).ConfigureAwait(false);
        if (model.StableId is { } stableId
            && !(await StablesAsync(propertyId, ct).ConfigureAwait(false)).Any(x => x.Id == stableId && x.Parent == null))
        {
            throw ComplianceRequestException.NotFound(MiljoetilsynErrors.SectionNotFound);
        }

        // Every live name below the parent, closed ones included: a closed area keeps its name.
        var taken = await db.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ParentId == model.StableId && x.WorkflowState != Removed)
            .Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false);
        var toCreate = ResolveSectionNames(model, taken);
        var created = new List<int>();
        foreach (var sectionName in toCreate)
        {
            var made = await shared.CreateAsync(propertyId, new SharedLocationCreateModel
            {
                Kind = PropertyLocationKind.Stable, ParentId = model.StableId, Name = sectionName,
                Modules = [LocationModule.Compliance]
            }, ct).ConfigureAwait(false);
            created.Add(made.Model);
        }

        if (model.IsOn)
        {
            await UnderLockAsync(() => WriteSectionElementsAsync(set.Id, propertyId, created, [], ct), ct)
                .ConfigureAwait(false);
        }

        return new OperationDataResult<List<int>>(true, created);
    }

    /// <summary>"Næste: Tjeklister": per property the sections that get the per-section task; the others lose it.</summary>
    public async Task<OperationResult> SaveSectionsAsync(MiljoetilsynSectionsSaveModel model,
        CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var wanted = (model.Properties ?? []).GroupBy(x => x.PropertyId).Select(g => g.Last()).ToList();
        if (wanted.Count == 0)
        {
            // No chosen property has the per-section task: nothing to save, and RequirePropertiesAsync refuses an empty list.
            return new OperationResult(true);
        }

        await RequirePropertiesAsync(wanted.Select(x => x.PropertyId).ToList(), ct).ConfigureAwait(false);
        var plan = new List<(int PropertyId, List<int> On)>();
        foreach (var property in wanted)
        {
            var sections = (await StablesAsync(property.PropertyId, ct).ConfigureAwait(false))
                .Where(x => !x.HasChildStable).Select(x => x.Id).ToHashSet();
            var on = (property.SectionIds ?? []).Distinct().ToList();
            if (on.Any(id => !sections.Contains(id)))
            {
                throw ComplianceRequestException.NotFound(MiljoetilsynErrors.SectionNotFound);
            }

            plan.Add((property.PropertyId, on));
        }

        await UnderLockAsync(async () =>
        {
            foreach (var (propertyId, on) in plan)
            {
                // Every other section row goes, also one of a former section that has since got sections inside it.
                await WriteSectionElementsAsync(set.Id, propertyId, on, null, ct).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// × on a section: it loses the per-section task first. One with something inside it then stays as it is. A section
    /// that has had a control is closed with its controls (rounds and reports kept); one that never had is deleted when
    /// only Compliance uses it, or loses only the Compliance module when another module uses it. A refusal of that close or delete
    /// (an open Halebid outbreak, placed chemicals) is answered, and the section stays without the task.
    /// </summary>
    public async Task<OperationResult> DeleteSectionAsync(int id, CancellationToken ct = default)
    {
        var set = await RequireSetAsync(ct).ConfigureAwait(false);
        var area = await db.PropertyLocations.AsNoTracking()
                       .Where(x => x.Id == id && x.WorkflowState != Removed && x.Kind == PropertyLocationKind.Stable
                                   && x.Modules.Any(m => m.Module == LocationModule.Compliance
                                                         && m.WorkflowState != Removed))
                       .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                   ?? throw ComplianceRequestException.NotFound(MiljoetilsynErrors.SectionNotFound);

        await UnderLockAsync(() => WriteSectionElementsAsync(set.Id, area.PropertyId, [], [id], ct), ct)
            .ConfigureAwait(false);

        if (await db.PropertyLocations.AnyAsync(x => x.ParentId == id && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            // Something is inside it (a section, a Halebid pen): the area stays as it is, only without the task.
            return new OperationResult(true);
        }

        if ((await AreasWithControlsAsync([id], ct).ConfigureAwait(false)).Count > 0)
        {
            return await shared.CloseAsync(id, closeControls: true, ct).ConfigureAwait(false);
        }

        var others = await db.PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == id && x.WorkflowState != Removed && x.Module != LocationModule.Compliance)
            .Select(x => x.Module).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return others.Count == 0
            ? await shared.DeleteAsync(id, closeControls: false, ct).ConfigureAwait(false)
            : await shared.SetModulesAsync(id, new SharedLocationModulesModel { Modules = others }, ct)
                .ConfigureAwait(false);
    }

    /// <summary>
    /// The names to make. With <see cref="MiljoetilsynSectionsCreateModel.Names"/> exactly those (duplicates collapsed,
    /// names already taken skipped, 1 to 100); else <c>Count</c> names "‹Navn› N" going on after the highest taken.
    /// </summary>
    internal static List<string> ResolveSectionNames(MiljoetilsynSectionsCreateModel model, IReadOnlyCollection<string?> taken)
    {
        var have = taken.Select(x => (x ?? string.Empty).Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (model.Names != null)
        {
            var names = model.Names.Select(x => x?.Trim() ?? string.Empty).Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count is < 1 or > MaxNamedSectionsAtOnce)
            {
                throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.SectionCountInvalid);
            }

            if (names.Any(x => x.Length > 240))
            {
                throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameInvalid);
            }

            return names.Where(x => !have.Contains(x)).ToList();
        }

        if (model.Count is < 1 or > MaxSectionsAtOnce)
        {
            throw ComplianceRequestException.BadRequest(MiljoetilsynErrors.SectionCountInvalid);
        }

        var name = model.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameInvalid);
        }

        return Enumerable.Range(NextSectionNumber(taken, name), model.Count).Select(n => $"{name} {n}").ToList();
    }

    /// <summary>"Farestald afsnit" with "Farestald afsnit 2" taken gives 3; nothing taken gives 1. Case is ignored.</summary>
    internal static int NextSectionNumber(IEnumerable<string?> taken, string name)
    {
        var pattern = new Regex($"^{Regex.Escape(name)}\\s+(\\d{{1,6}})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var highest = taken.Select(x => pattern.Match(x?.Trim() ?? string.Empty))
            .Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value))
            .DefaultIfEmpty(0)
            .Max();
        return highest + 1;
    }

    private sealed record StableArea(int Id, string Name, int SortOrder, StableArea? Parent, bool HasChildStable);

    /// <summary>The property's open stables with the Compliance module, each with the stable it is in (if any).</summary>
    private async Task<List<StableArea>> StablesAsync(int propertyId, CancellationToken ct)
    {
        var rows = await SharedAreaStore.LiveAndOpen(db, propertyId, LocationModule.Compliance).AsNoTracking()
            .Where(x => x.Kind == PropertyLocationKind.Stable)
            .Select(x => new { x.Id, x.Name, x.SortOrder, x.ParentId })
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(x => x.Id).ToHashSet();
        var parents = rows.Where(x => x.ParentId == null || !ids.Contains(x.ParentId.Value))
            .ToDictionary(x => x.Id, x => new StableArea(x.Id, x.Name ?? string.Empty, x.SortOrder, null,
                rows.Any(c => c.ParentId == x.Id)));
        return rows
            .Select(x => parents.GetValueOrDefault(x.Id)
                         ?? new StableArea(x.Id, x.Name ?? string.Empty, x.SortOrder,
                             x.ParentId is { } p ? parents.GetValueOrDefault(p) : null,
                             rows.Any(c => c.ParentId == x.Id)))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name, DanishNames).ThenBy(x => x.Id)
            .ToList();
    }

    private async Task<HashSet<int>> AreasWithControlsAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct) =>
        (await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyLocationId != null && areaIds.Contains(x.PropertyLocationId.Value)
                        && x.WorkflowState != Removed)
            .Select(x => x.PropertyLocationId!.Value)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false))
        .ToHashSet();

    /// <summary>
    /// Inside the lock: for every per-section task the property has ticked in step 1, the rows of <paramref name="on"/>
    /// live (a removed row revived) and those of <paramref name="off"/> removed; with <paramref name="off"/> null every
    /// other section row is removed. Without a setup nothing is written.
    /// </summary>
    private async Task WriteSectionElementsAsync(int setId, int propertyId, IReadOnlyCollection<int> on,
        IReadOnlyCollection<int>? off, CancellationToken ct)
    {
        if (await RolloutIdAsync(setId, ct).ConfigureAwait(false) is not { } rolloutId)
        {
            return;
        }

        var sectionRows = (await ElementRowsAsync(setId, ct).ConfigureAwait(false))
            .Where(x => x.AppliesTo == ControlAppliesTo.EachSelectedStable).Select(x => x.SetTemplateId).ToList();
        var rows = await db.ControlSetupElements
            .Where(x => x.ControlRolloutId == rolloutId && x.PropertyId == propertyId
                        && sectionRows.Contains(x.ControlSetTemplateId))
            .ToListAsync(ct).ConfigureAwait(false);
        var active = rows.Where(x => x.LocationKey == 0 && x.WorkflowState != Removed)
            .Select(x => x.ControlSetTemplateId).ToList();
        foreach (var setTemplateId in active)
        {
            foreach (var sectionId in on)
            {
                var row = rows.FirstOrDefault(x => x.ControlSetTemplateId == setTemplateId && x.LocationKey == sectionId);
                if (row == null)
                {
                    await new ControlSetupElement
                    {
                        ControlRolloutId = rolloutId, PropertyId = propertyId, ControlSetTemplateId = setTemplateId,
                        PropertyLocationId = sectionId, LocationKey = sectionId
                    }.Create(db).ConfigureAwait(false);
                }
                else if (row.WorkflowState == Removed)
                {
                    row.WorkflowState = Constants.WorkflowStates.Created;
                    await row.Update(db).ConfigureAwait(false);
                }
            }
        }

        foreach (var row in rows.Where(x => x.LocationKey != 0 && x.WorkflowState != Removed
                                            && (off?.Contains(x.LocationKey) ?? !on.Contains(x.LocationKey))))
        {
            await row.Delete(db).ConfigureAwait(false);
        }
    }
}
