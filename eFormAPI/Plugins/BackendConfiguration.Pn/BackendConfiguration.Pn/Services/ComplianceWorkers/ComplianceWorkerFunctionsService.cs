#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using ChemicalInventoryService;
using ComplianceRoleRights;
using ComplianceTemplates;
using Infrastructure.Models;
using Infrastructure.Models.ComplianceWorkers;
using Leder;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using SharedAreas;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere › Opsætning" (R12, spec 2026-12-26-compliance-r12-worker-functions-design.md).
/// It shows and writes today's flags (M5) through <see cref="WorkerFunctionWriter"/>. The values are read from the
/// same IndexDeviceUser the old page and Oversigt read, so the three always agree. While the Rolle-rettigheder switch
/// is on (R17b), each row also carries its role's standard and own choices, and an approved change is stored as the
/// worker's own choice where it differs from the standard (ticking back to the standard deletes it).
/// </summary>
public sealed class ComplianceWorkerFunctionsService(
    IBackendConfigurationAssignmentWorkerService workers,
    ComplianceWorkerCoverageService coverage,
    IChemicalInventoryService chemicals,
    BackendConfigurationPnDbContext db,
    IUserService userService,
    IBackendConfigurationLocalizationService localization,
    IEFormCoreService coreHelper,
    TimePlanningPnDbContext timePlanning)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private readonly WorkerFunctionWriter writer =
        new(workers, chemicals, db, userService, localization, coreHelper, timePlanning);

    public async Task<OperationDataResult<WorkerFunctionsModel>> IndexAsync(CancellationToken ct = default)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var siteIds = active.Select(x => x.SiteId).ToList();
        var profiles = await (from p in db.WorkerProfiles.AsNoTracking()
                join r in db.WorkerRoles.AsNoTracking() on p.RoleId equals r.Id into roles
                from r in roles.DefaultIfEmpty()
                where p.WorkflowState != Removed && siteIds.Contains(p.SiteId)
                select new
                {
                    p.SiteId, p.Initials, p.RoleId, RoleName = r == null ? null : r.Name,
                    // A removed role is no role, as everywhere else the role is read.
                    RoleKey = r == null || r.WorkflowState == Removed ? null : r.Key
                })
            .ToDictionaryAsync(x => x.SiteId, ct).ConfigureAwait(false);
        var sets = await writer.FactSetsAsync(siteIds, ct).ConfigureAwait(false);
        // R17a: "Leder (fra rollen)" marks a role leader without a tick, only while the switch is on.
        var roleRights = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false);
        var roleLeaders = roleRights
            ? await LederAssignmentStore.RoleLeaderSiteIdsAsync(db, siteIds).ConfigureAwait(false)
            : [];
        roleLeaders.ExceptWith(await LederAssignmentStore.LiveSiteIdsAsync(db, roleLeaders).ConfigureAwait(false));
        // R17b: the own choices are read only while the switch is on.
        var choices = roleRights
            ? await WorkerFunctionChoiceStore.LiveAsync(db, siteIds, ct).ConfigureAwait(false)
            : [];

        var rows = active.Select(user =>
        {
            var profile = profiles.GetValueOrDefault(user.SiteId);
            var facts = WorkerFunctionWriter.Facts(user, sets);
            var row = new WorkerFunctionsRow
            {
                SiteId = user.SiteId,
                FirstName = user.UserFirstName ?? "",
                LastName = user.UserLastName ?? "",
                Initials = profile?.Initials,
                EmployeeNo = user.EmployeeNo ?? "",
                RoleId = profile?.RoleId,
                RoleName = profile?.RoleName,
                RoleLeader = roleLeaders.Contains(user.SiteId),
                TagIds = user.Tags ?? [],
                // M6: Compliance follows the groups in Kontroller; shown ticked for a worker with property access.
                Compliance = sets.Live.Contains(user.SiteId),
                Adhoc = WorkerFunctionWriter.Value(user, WorkerFunctionNames.Adhoc),
                Archive = WorkerFunctionWriter.Value(user, WorkerFunctionNames.Archive),
                Halebid = user.HalebidApp?.HasAccess == true,
                Chemical = WorkerFunctionWriter.Value(user, WorkerFunctionNames.Chemical),
                TimeRegistration = user.TimeApp?.HasAccess == true
            };
            row.Locks = new WorkerFunctionLocks
            {
                Adhoc = LockText(WorkerFunctionNames.Adhoc, row.Adhoc, facts),
                Archive = LockText(WorkerFunctionNames.Archive, row.Archive, facts),
                Chemical = LockText(WorkerFunctionNames.Chemical, row.Chemical, facts)
            };
            if (roleRights && RoleStandards.For(profile?.RoleKey) is { } standard)
            {
                var own = choices.GetValueOrDefault(user.SiteId);
                row.RoleStandard = WorkerFunctionNames.Writable.Where(standard.Contains).ToList();
                // An own choice is a stored one, or a flag changed elsewhere that the next sync stores as one.
                row.OwnChoice = WorkerFunctionNames.Writable
                    .Where(fn => own?.ContainsKey(fn) == true || WorkerFunctionWriter.Value(user, fn) != standard.Contains(fn))
                    .ToList();
            }

            return row;
        });

        return new OperationDataResult<WorkerFunctionsModel>(true, new WorkerFunctionsModel
        {
            DraftScope = ComplianceDraftScope.For(db, userService.UserId),
            RoleRightsEnabled = roleRights,
            Rows = rows.OrderBy(x => x.FirstName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.LastName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.SiteId).ToList()
        });
    }

    /// <summary>
    /// "Godkend og overfør": under R10's worker lock (no Redigér, Ophør or bulk Tildel runs at the same time), worker by
    /// worker in site id order. One cell's refusal is listed and the next cell goes on. Each worker is read again just
    /// before its writes (the old page takes no lock): a save never sends back a model older than that read. While the
    /// Rolle-rettigheder switch is on, each worker's own choices are then stored from the flags as they landed (R17b).
    /// </summary>
    public Task<OperationDataResult<WorkerFunctionsApplyResult>> ApplyAsync(WorkerFunctionsApplyModel model,
        CancellationToken ct = default)
    {
        var errors = WorkerFunctionRules.Validate(model.Changes);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        return coverage.LockedAsync(async () =>
        {
            var roleRights = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false);
            var result = new WorkerFunctionsApplyResult();
            var landed = new List<DeviceUserModel>();
            foreach (var group in model.Changes!.GroupBy(x => x.SiteId).OrderBy(x => x.Key))
            {
                if (await writer.ApplyWorkerAsync(group.Key, group.ToList(), result, ct).ConfigureAwait(false) is { } after)
                {
                    landed.Add(after);
                }
            }

            if (roleRights)
            {
                await RoleStandardsChoices.RecordAsync(db, landed, userService.UserId, ct).ConfigureAwait(false);
            }

            return new OperationDataResult<WorkerFunctionsApplyResult>(true, result);
        });
    }

    private string? LockText(string fn, bool current, WorkerFunctionRules.Facts facts) =>
        WorkerFunctionRules.LockOfCell(fn, current, facts) is { } key ? localization.GetString(key) : null;
}
