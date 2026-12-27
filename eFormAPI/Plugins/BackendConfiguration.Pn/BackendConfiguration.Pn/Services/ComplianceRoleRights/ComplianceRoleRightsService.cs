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
/// its preview and its write. The leader rule is not written: the app-only reads of <see cref="LederAssignmentStore"/>
/// read the switch live. The role standards (R17b) are: turning the switch on runs
/// <see cref="ComplianceRoleStandardsSync.SwitchOnAsync"/>, and the preview lists its gains. Without
/// <paramref name="standards"/> (R17a's own tests) only the leader rule is previewed and the switch is only written.
/// </summary>
public sealed class ComplianceRoleRightsService(
    IBackendConfigurationAssignmentWorkerService workers,
    BackendConfigurationPnDbContext db,
    ComplianceRoleStandardsSync? standards = null)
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
        var leaders = await LederAssignmentStore.RoleLeaderSiteIdsAsync(db, siteIds).ConfigureAwait(false);
        leaders.ExceptWith(await LederAssignmentStore.LiveSiteIdsAsync(db, leaders).ConfigureAwait(false));
        // R17b: the functions the role standards would add, and those R12 would refuse.
        var plans = standards == null
            ? []
            : (await standards.SwitchOnPlansAsync(active, ct).ConfigureAwait(false)).ToDictionary(x => x.User.SiteId);
        var listed = leaders.Concat(plans.Values.Where(x => x.Changes.Count > 0).Select(x => x.User.SiteId)).ToHashSet();
        var listedIds = listed.ToList();

        var roleNames = await (from p in db.WorkerProfiles.AsNoTracking()
                join r in db.WorkerRoles.AsNoTracking() on p.RoleId equals r.Id
                where p.WorkflowState != Removed && listedIds.Contains(p.SiteId)
                select new { p.SiteId, r.Name })
            .ToDictionaryAsync(x => x.SiteId, x => x.Name, ct).ConfigureAwait(false);
        var properties = (await (from pw in db.PropertyWorkers.AsNoTracking()
                    join property in db.Properties.AsNoTracking() on pw.PropertyId equals property.Id
                    where pw.WorkflowState != Removed && property.WorkflowState != Removed
                          && listedIds.Contains(pw.WorkerId)
                    select new { pw.WorkerId, property.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(x => x.WorkerId, x => x.Name);

        var rows = active.Where(user => listed.Contains(user.SiteId))
            .Select(user =>
            {
                var plan = plans.GetValueOrDefault(user.SiteId);
                var gains = new List<string>();
                if (leaders.Contains(user.SiteId))
                {
                    gains.Add(RoleRightsGains.AppLeader);
                }

                gains.AddRange(plan?.Allowed.Select(x => x.Fn) ?? []);
                return new RoleRightsPreviewWorker
                {
                    SiteId = user.SiteId,
                    FirstName = user.UserFirstName ?? "",
                    LastName = user.UserLastName ?? "",
                    RoleName = roleNames.GetValueOrDefault(user.SiteId),
                    Properties = properties[user.SiteId].Distinct()
                        .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList(),
                    Gains = gains,
                    Refused = plan?.ShownRefusals ?? []
                };
            })
            .OrderBy(x => x.FirstName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.LastName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SiteId)
            .ToList();

        return new OperationDataResult<RoleRightsPreviewModel>(true, new RoleRightsPreviewModel
        {
            Enabled = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false),
            Workers = rows,
            KeepCount = plans.Values.Count(x => x.KeepsOwnRight)
        });
    }

    /// <summary>
    /// Off only writes the switch: role-derived app leader rights end, and the flags keep their values. On also applies
    /// the role standards' gains (R17b) and answers what was written and refused.
    /// </summary>
    public async Task<OperationDataResult<RoleStandardsSyncResult>> SetAsync(bool enabled, CancellationToken ct = default)
    {
        if (enabled && standards != null)
        {
            return new OperationDataResult<RoleStandardsSyncResult>(true,
                await standards.SwitchOnAsync(ct).ConfigureAwait(false));
        }

        await ComplianceRoleRightsSwitch.SetAsync(db, enabled, ct).ConfigureAwait(false);
        return new OperationDataResult<RoleStandardsSyncResult>(true, new RoleStandardsSyncResult());
    }

    /// <summary>What saving <paramref name="roleId"/> on the worker would change (the Redigér dialog, R17b).</summary>
    public async Task<OperationDataResult<RoleChangePreviewModel>> RoleChangePreviewAsync(int siteId, int? roleId,
        CancellationToken ct = default) =>
        new(true, standards == null
            ? new RoleChangePreviewModel()
            : await standards.RoleChangePreviewAsync(siteId, roleId, ct).ConfigureAwait(false));
}
