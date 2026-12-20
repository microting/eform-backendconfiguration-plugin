#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Errors = BackendConfiguration.Pn.Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationErrors;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>The round: its Compliance row, its control, and the property's workers.</summary>
internal sealed partial class ComplianceOfficeRegistrationService
{
    /// <summary>The round's control: a live link of a live rollout whose planning is the round's, on its property.</summary>
    private sealed record OfficeRound(ControlTaskLink Link, string PropertyName, string ControlName,
        ControlEffectiveState State);

    /// <summary>The round's Compliance row, removed or not (a registered round's row is removed).</summary>
    private async Task<Compliance> ComplianceAsync(int complianceId, CancellationToken ct) =>
        await dbContext.Compliances.AsNoTracking().FirstOrDefaultAsync(x => x.Id == complianceId, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(Errors.RoundNotFound);

    private async Task<OfficeRound> RoundAsync(Compliance compliance, MicrotingDbContext sdk, CancellationToken ct)
    {
        var link = compliance.PlanningId <= 0
            ? null
            : await (from l in dbContext.ControlTaskLinks.AsNoTracking()
                     join r in dbContext.ControlRollouts.AsNoTracking() on l.ControlRolloutId equals r.Id
                     where l.WorkflowState != Removed && r.WorkflowState != Removed
                           && l.ItemPlanningId == compliance.PlanningId && l.PropertyId == compliance.PropertyId
                     orderby l.Generation descending, l.Id descending
                     select l)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var propertyName = link == null
            ? null
            : await dbContext.Properties.AsNoTracking()
                .Where(x => x.Id == compliance.PropertyId && x.WorkflowState != Removed)
                .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (link == null || propertyName == null)
        {
            throw ComplianceRequestException.NotFound(Errors.RoundNotFound);
        }

        var taskActive = link.AreaRulePlanningId == 0
            ? null
            : await dbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => x.Id == link.AreaRulePlanningId && x.WorkflowState != Removed)
                .Select(x => (bool?)x.Status).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var name = await ControlNameAsync(link, await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false),
            ct).ConfigureAwait(false);
        return new OfficeRound(link, propertyName, name,
            ControlEffectiveStateReader.Read(link.State, taskActive, link.AreaRulePlanningId != 0));
    }

    /// <summary>The control's name as the Status tab names it (<see cref="ControlNaming.Pick"/>).</summary>
    private async Task<string> ControlNameAsync(ControlTaskLink link, int danishId, CancellationToken ct)
    {
        var taskName = link.AreaRulePlanningId == 0
            ? null
            : await (from task in dbContext.AreaRulePlannings.AsNoTracking()
                     join text in dbContext.AreaRuleTranslations.AsNoTracking() on task.AreaRuleId equals text.AreaRuleId
                     where task.Id == link.AreaRulePlanningId && task.WorkflowState != Removed
                           && text.LanguageId == danishId && text.WorkflowState != Removed
                     select text.Name)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return ControlNaming.Pick(taskName, link.WrittenName);
    }

    private Task<bool> RegisteredAsync(int caseId, CancellationToken ct) =>
        dbContext.ControlOfficeRegistrations.AsNoTracking()
            .AnyAsync(x => x.MicrotingSdkCaseId == caseId && x.WorkflowState != Removed, ct);

    // ------------------------------------------------------------------ the workers

    /// <summary>The site ids of the property's live workers.</summary>
    private Task<List<int>> WorkerSiteIdsAsync(int propertyId, CancellationToken ct) =>
        dbContext.PropertyWorkers.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .Select(x => x.WorkerId).Distinct()
            .ToListAsync(ct);

    /// <summary>The live sites that are live workers of the property, by name.</summary>
    private async Task<List<OfficeRegistrationWorkerModel>> WorkersAsync(int propertyId, MicrotingDbContext sdk,
        CancellationToken ct)
    {
        var siteIds = await WorkerSiteIdsAsync(propertyId, ct).ConfigureAwait(false);
        return siteIds.Count == 0
            ? []
            : (await sdk.Sites.AsNoTracking()
                    .Where(x => siteIds.Contains(x.Id) && x.WorkflowState != Removed)
                    .Select(x => new OfficeRegistrationWorkerModel { SiteId = x.Id, Name = x.Name ?? "" })
                    .ToListAsync(ct).ConfigureAwait(false))
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.SiteId)
                .ToList();
    }

    private async Task<bool> WorksOnPropertyAsync(int siteId, int propertyId, MicrotingDbContext sdk,
        CancellationToken ct) =>
        siteId > 0
        && (await WorkerSiteIdsAsync(propertyId, ct).ConfigureAwait(false)).Contains(siteId)
        && await sdk.Sites.AsNoTracking().AnyAsync(x => x.Id == siteId && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);

    /// <summary>
    /// The worker who completed most of this control's rounds on the property, over every generation and own point
    /// of its key (removed links included: a closed and recreated control keeps its history); a tie goes to the
    /// lowest site id. Only a current worker of the property is chosen.
    /// </summary>
    private async Task<int?> DefaultWorkerAsync(ControlTaskLink control,
        IReadOnlyList<OfficeRegistrationWorkerModel> workers, CancellationToken ct)
    {
        var current = workers.Select(x => x.SiteId).ToHashSet();
        if (current.Count == 0)
        {
            return null;
        }

        var planningIds = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == control.PropertyId && x.ControlTemplateId == control.ControlTemplateId
                        && x.LocationKey == control.LocationKey && x.ItemPlanningId > 0)
            .Select(x => x.ItemPlanningId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        var doneBy = await itemsPlanningDbContext.PlanningCaseSites.AsNoTracking()
            .Where(x => planningIds.Contains(x.PlanningId) && x.WorkflowState != Removed && x.Status == 100
                        && x.DoneByUserId > 0)
            .GroupBy(x => x.DoneByUserId)
            .Select(g => new { SiteId = g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        return doneBy.Where(x => current.Contains(x.SiteId))
            .OrderByDescending(x => x.Count).ThenBy(x => x.SiteId)
            .Select(x => (int?)x.SiteId)
            .FirstOrDefault();
    }
}
