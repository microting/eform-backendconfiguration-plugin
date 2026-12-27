#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using ChemicalInventoryService;
using ComplianceRoleRights;
using ComplianceTemplates;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Infrastructure.Models.Chemicals;
using Infrastructure.Models.ComplianceWorkers;
using Leder;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.TimePlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using SharedAreas;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere › Opsætning" (R12, spec 2026-12-26-compliance-r12-worker-functions-design.md).
/// It shows and writes today's flags; nothing new is stored (M5). Arkiv is written through UpdateDeviceUser, Adhoc
/// through the assignment Update (both shared with the old dialog), and Kemi through the call Kemi › Rettigheder makes.
/// The values are read from the same IndexDeviceUser the old page and Oversigt read, so the three always agree.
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

    public async Task<OperationDataResult<WorkerFunctionsModel>> IndexAsync(CancellationToken ct = default)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var siteIds = active.Select(x => x.SiteId).ToList();
        var profiles = await (from p in db.WorkerProfiles.AsNoTracking()
                join r in db.WorkerRoles.AsNoTracking() on p.RoleId equals r.Id into roles
                from r in roles.DefaultIfEmpty()
                where p.WorkflowState != Removed && siteIds.Contains(p.SiteId)
                select new { p.SiteId, p.Initials, p.RoleId, RoleName = r == null ? null : r.Name })
            .ToDictionaryAsync(x => x.SiteId, ct).ConfigureAwait(false);
        var sets = await FactSetsAsync(siteIds, ct).ConfigureAwait(false);
        // R17a: "Leder (fra rollen)" marks a role leader without a tick, only while the switch is on.
        var roleRights = await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false);
        var roleLeaders = roleRights
            ? await LederAssignmentStore.RoleLeaderSiteIdsAsync(db, siteIds).ConfigureAwait(false)
            : [];
        roleLeaders.ExceptWith(await LederAssignmentStore.LiveSiteIdsAsync(db, roleLeaders).ConfigureAwait(false));

        var rows = active.Select(user =>
        {
            var profile = profiles.GetValueOrDefault(user.SiteId);
            var facts = Facts(user, sets);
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
                Adhoc = Value(user, WorkerFunctionNames.Adhoc),
                Archive = Value(user, WorkerFunctionNames.Archive),
                Halebid = user.HalebidApp?.HasAccess == true,
                Chemical = Value(user, WorkerFunctionNames.Chemical),
                TimeRegistration = user.TimeApp?.HasAccess == true
            };
            row.Locks = new WorkerFunctionLocks
            {
                Adhoc = LockText(WorkerFunctionNames.Adhoc, row.Adhoc, facts),
                Archive = LockText(WorkerFunctionNames.Archive, row.Archive, facts),
                Chemical = LockText(WorkerFunctionNames.Chemical, row.Chemical, facts)
            };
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
    /// before its writes (the old page takes no lock): a save never sends back a model older than that read.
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
            var result = new WorkerFunctionsApplyResult();
            foreach (var group in model.Changes!.GroupBy(x => x.SiteId).OrderBy(x => x.Key))
            {
                await ApplyWorkerAsync(group.Key, group.ToList(), result, ct).ConfigureAwait(false);
            }

            return new OperationDataResult<WorkerFunctionsApplyResult>(true, result);
        });
    }

    private async Task ApplyWorkerAsync(int siteId, List<WorkerFunctionChange> cells, WorkerFunctionsApplyResult result,
        CancellationToken ct)
    {
        // The fresh read: a worker resigned or changed on the old page since the matrix was read is seen here.
        var user = await ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
        if (user == null)
        {
            cells.ForEach(x => Refuse(result, x, ComplianceWorkerErrors.NotFound));
            return;
        }

        // The app flags Value reads are of the read before any write: a write does not change them.
        var facts = Facts(user, await FactSetsAsync([siteId], ct).ConfigureAwait(false));
        var written = new List<WorkerFunctionChange>();
        foreach (var cell in cells)
        {
            if (Value(user, cell.Fn) == cell.Value)
            {
                result.Applied++;
                continue;
            }

            if (WorkerFunctionRules.Lock(cell.Fn, cell.Value, facts) is { } reason)
            {
                Refuse(result, cell, reason);
                continue;
            }

            // Read again right before every write: another cell's write of this worker may have run first and taken a
            // while, and a change on the old page meanwhile (a resign) must not be undone by a save built from an older read.
            var current = await ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
            if (current == null)
            {
                Refuse(result, cell, ComplianceWorkerErrors.NotFound);
                continue;
            }

            var message = cell.Fn switch
            {
                WorkerFunctionNames.Archive => await WriteArchiveAsync(current, cell.Value).ConfigureAwait(false),
                WorkerFunctionNames.Adhoc => await WriteAdhocAsync(current, cell.Value).ConfigureAwait(false),
                WorkerFunctionNames.Chemical => await WriteChemicalAsync(siteId, cell.Value, ct).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(cells), cell.Fn, null)
            };
            if (message == null)
            {
                written.Add(cell);
            }
            else
            {
                Refuse(result, cell, message);
            }
        }

        if (written.Count == 0)
        {
            return;
        }

        // A safety net: a shared save can answer success and still skip a flag (UpdateDeviceUser skips its group work
        // when the login cannot be touched). Read the worker again and refuse what did not land.
        var after = await ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
        foreach (var cell in written)
        {
            if (after != null && Value(after, cell.Fn) == cell.Value)
            {
                result.Applied++;
            }
            else
            {
                Refuse(result, cell, ComplianceWorkerErrors.FunctionsNotApplied);
            }
        }
    }

    /// <summary>
    /// Arkiv: UpdateDeviceUser on the worker's own model, as IndexDeviceUser returns it, so every field the matrix does
    /// not show keeps its value (as R13's bulk Tildel sprog does). The shared save's refusal message, or null.
    /// </summary>
    private async Task<string?> WriteArchiveAsync(DeviceUserModel current, bool value)
    {
        current.ArchiveEnabled = value;
        var updated = await workers.UpdateDeviceUser(current).ConfigureAwait(false);
        return updated.Success ? null : updated.Message;
    }

    /// <summary>
    /// Adhoc: the assignment Update the old dialog's save ends with, on the worker's current properties. It owns the
    /// flag: it writes TaskManagementEnabled on every one of the worker's property rows and deploys or retracts the Adhoc
    /// eForms. The refusal message, or null.
    /// </summary>
    private async Task<string?> WriteAdhocAsync(DeviceUserModel current, bool value)
    {
        var assigned = await workers.Update(new PropertyAssignWorkersModel
        {
            SiteId = current.SiteId,
            Assignments = current.PropertyIds.Distinct()
                .Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true }).ToList(),
            TimeRegistrationEnabled = current.TimeRegistrationEnabled == true,
            TaskManagementEnabled = value
        }).ConfigureAwait(false);
        return assigned.Success ? null : assigned.Message;
    }

    /// <summary>
    /// Kemi on every live property of the worker, through Kemi › Rettigheder's call. A tick gives View and Register and
    /// keeps the other flags; an untick takes View and Register (option B). The failure's message, or null.
    /// </summary>
    private async Task<string?> WriteChemicalAsync(int siteId, bool value, CancellationToken ct)
    {
        var propertyIds = await LivePropertyIds(siteId).ToListAsync(ct).ConfigureAwait(false);
        var stored = await db.ChemicalWorkerPermissions.AsNoTracking()
            .Where(x => x.WorkerId == siteId && x.WorkflowState != Removed && propertyIds.Contains(x.PropertyId))
            .ToDictionaryAsync(x => x.PropertyId, ct).ConfigureAwait(false);
        var caller = ChemicalCaller.Web(userService.UserId);
        foreach (var propertyId in propertyIds.Order())
        {
            var flags = stored.TryGetValue(propertyId, out var row)
                ? ChemicalPermissionService.ToFlags(row)
                : ChemicalPermissionFlagsModel.None;
            try
            {
                await chemicals.SetWorkerPermissionsAsync(caller, propertyId,
                        [new ChemicalSetWorkerPermissionCommand(siteId, flags with { View = value, Register = value })])
                    .ConfigureAwait(false);
            }
            catch (Exception e) when (e is ArgumentException or ChemicalPermissionDeniedException or ChemicalNotFoundException)
            {
                return e.Message;
            }
        }

        return null;
    }

    /// <summary>
    /// The active worker as the old page lists it, or null, read fresh. IndexDeviceUser reads AssignedSites with a
    /// tracking query on the request's scoped time-planning context, so tracked rows are detached first; otherwise a
    /// change another request made (EnableMobileAccess, shift settings) comes back stale and is saved again.
    /// </summary>
    private async Task<DeviceUserModel?> ActiveWorkerOrNullAsync(int siteId)
    {
        var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var active = await (from site in sdk.Sites.AsNoTracking()
                join siteWorker in sdk.SiteWorkers.AsNoTracking() on site.Id equals siteWorker.SiteId
                join worker in sdk.Workers.AsNoTracking() on siteWorker.WorkerId equals worker.Id
                where site.Id == siteId && site.WorkflowState != Removed && !worker.Resigned
                select site.Id)
            .AnyAsync().ConfigureAwait(false);
        if (!active)
        {
            return null;
        }

        DetachTrackedAssignedSites();
        return (await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false)).FirstOrDefault(x => x.SiteId == siteId);
    }

    private void DetachTrackedAssignedSites()
    {
        foreach (var entry in timePlanning.ChangeTracker.Entries<AssignedSite>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>What the cell shows: the same app flags the old page's columns and Oversigt's "n af 6" read.</summary>
    private static bool Value(DeviceUserModel user, string fn) => fn switch
    {
        WorkerFunctionNames.Adhoc => user.AdHocApp?.HasAccess == true,
        WorkerFunctionNames.Archive => user.ArchiveApp?.HasAccess == true,
        WorkerFunctionNames.Chemical => user.ChemistryApp?.HasAccess == true,
        _ => throw new ArgumentOutOfRangeException(nameof(fn), fn, null)
    };

    /// <summary>What the lock rules read from the database, for a set of workers.</summary>
    private sealed record FactSets(HashSet<int> Live, HashSet<int> ChemicalAdmins, HashSet<int> OtherChemicalRights);

    private async Task<FactSets> FactSetsAsync(List<int> siteIds, CancellationToken ct) => new(
        await LiveSiteIdsAsync(siteIds, ct).ConfigureAwait(false),
        await ChemicalPermissionSitesAsync(siteIds, x => x.Admin, ct).ConfigureAwait(false),
        await ChemicalPermissionSitesAsync(siteIds, x => x.Remove || x.Stock || x.ManageLocations, ct)
            .ConfigureAwait(false));

    private static WorkerFunctionRules.Facts Facts(DeviceUserModel user, FactSets sets) => new(
        HasProperty: sets.Live.Contains(user.SiteId),
        HasOpenAdhocTasks: user.HasWorkOrdersAssigned,
        HasLoginEmail: WorkerFunctionRules.IsLoginEmail(user.WorkerEmail),
        IsChemicalAdmin: sets.ChemicalAdmins.Contains(user.SiteId),
        HasOtherChemicalRights: sets.OtherChemicalRights.Contains(user.SiteId));

    private string? LockText(string fn, bool current, WorkerFunctionRules.Facts facts) =>
        WorkerFunctionRules.LockOfCell(fn, current, facts) is { } key ? localization.GetString(key) : null;

    private void Refuse(WorkerFunctionsApplyResult result, WorkerFunctionChange cell, string reason) =>
        result.Refused.Add(new WorkerFunctionRefusal
        {
            SiteId = cell.SiteId, Fn = cell.Fn, Reason = reason, Message = localization.GetString(reason)
        });

    /// <summary>PropertyWorker rows that are live, on a live property.</summary>
    private IQueryable<PropertyWorker> LivePropertyWorkers() =>
        from worker in db.PropertyWorkers.AsNoTracking()
        join property in db.Properties.AsNoTracking() on worker.PropertyId equals property.Id
        where worker.WorkflowState != Removed && property.WorkflowState != Removed
        select worker;

    private IQueryable<int> LivePropertyIds(int siteId) =>
        LivePropertyWorkers().Where(x => x.WorkerId == siteId).Select(x => x.PropertyId);

    /// <summary>The workers with a live PropertyWorker row on a live property.</summary>
    private async Task<HashSet<int>> LiveSiteIdsAsync(List<int> siteIds, CancellationToken ct) =>
        (await LivePropertyWorkers().Where(x => siteIds.Contains(x.WorkerId)).Select(x => x.WorkerId)
            .Distinct().ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

    /// <summary>
    /// The workers with a live Kemi permission row matching <paramref name="flags"/> on a property they still work on.
    /// Kemi's server checks each flag on its own (ChemicalPermissionFlagsModel.Allows): Admin, and Remove, Stock or
    /// ManageLocations without View, keep rights that an untick of View and Register would not take.
    /// </summary>
    private async Task<HashSet<int>> ChemicalPermissionSitesAsync(List<int> siteIds,
        Expression<Func<ChemicalWorkerPermission, bool>> flags, CancellationToken ct)
    {
        var permissions = db.ChemicalWorkerPermissions.AsNoTracking().Where(x => x.WorkflowState != Removed).Where(flags);
        return (await (from worker in LivePropertyWorkers()
                join permission in permissions
                    on new { worker.PropertyId, worker.WorkerId } equals new { permission.PropertyId, permission.WorkerId }
                where siteIds.Contains(worker.WorkerId)
                select worker.WorkerId)
            .Distinct().ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
    }
}
