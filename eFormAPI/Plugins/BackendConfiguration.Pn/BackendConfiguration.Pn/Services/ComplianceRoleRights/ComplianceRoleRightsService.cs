#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using ComplianceWorkers;
using Infrastructure.Models.ComplianceRoleRights;
using Leder;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The Rolle-rettigheder switch of Medarbejdere › Opsætning (R17a, spec 2026-12-27-compliance-r17-role-rights-design.md):
/// its preview and its write. The switch itself grants nothing here: the app-only reads of
/// <see cref="LederAssignmentStore"/> read it live.
/// </summary>
public sealed class ComplianceRoleRightsService(
    IBackendConfigurationAssignmentWorkerService workers,
    BackendConfigurationPnDbContext db)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Every active worker the switch would make a leader in the app: a live profile whose live role has IsLeader and
    /// no tick (a ticked worker is a Leder already). Nothing changes on the web (role leader = app only). Resigned workers are not listed: their Leder rights are inert (D-L18).
    /// </summary>
    public async Task<OperationDataResult<RoleRightsPreviewModel>> PreviewAsync(CancellationToken ct = default)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var siteIds = active.Select(x => x.SiteId).ToList();
        // Role leaders without a tick: the ones the switch makes a leader in the app.
        var gainingSet = await LederAssignmentStore.RoleLeaderSiteIdsAsync(db, siteIds).ConfigureAwait(false);
        gainingSet.ExceptWith(await LederAssignmentStore.LiveSiteIdsAsync(db, gainingSet).ConfigureAwait(false));
        var gaining = gainingSet.ToList();

        var roleNames = await (from p in db.WorkerProfiles.AsNoTracking()
                join r in db.WorkerRoles.AsNoTracking() on p.RoleId equals r.Id
                where p.WorkflowState != Removed && gaining.Contains(p.SiteId)
                select new { p.SiteId, r.Name })
            .ToDictionaryAsync(x => x.SiteId, x => x.Name, ct).ConfigureAwait(false);
        var properties = (await (from pw in db.PropertyWorkers.AsNoTracking()
                    join property in db.Properties.AsNoTracking() on pw.PropertyId equals property.Id
                    where pw.WorkflowState != Removed && property.WorkflowState != Removed
                          && gaining.Contains(pw.WorkerId)
                    select new { pw.WorkerId, property.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.WorkerId, x => x.Name);

        var rows = active.Where(user => gainingSet.Contains(user.SiteId))
            .Select(user => new RoleRightsPreviewWorker
            {
                SiteId = user.SiteId,
                FirstName = user.UserFirstName ?? "",
                LastName = user.UserLastName ?? "",
                RoleName = roleNames.GetValueOrDefault(user.SiteId),
                Properties = properties[user.SiteId].Distinct()
                    .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Gains = [RoleRightsGains.AppLeader]
            })
            .OrderBy(x => x.FirstName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.LastName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SiteId)
            .ToList();

        return new OperationDataResult<RoleRightsPreviewModel>(true, new RoleRightsPreviewModel
        {
            Enabled = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false),
            Workers = rows
        });
    }

    public async Task<OperationResult> SetAsync(bool enabled, CancellationToken ct = default)
    {
        await ComplianceRoleRightsSwitch.SetAsync(db, enabled, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }
}
