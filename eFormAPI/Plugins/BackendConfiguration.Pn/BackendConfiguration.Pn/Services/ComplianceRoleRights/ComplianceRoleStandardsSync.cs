#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using ChemicalInventoryService;
using ComplianceTemplates;
using ComplianceWorkers;
using InboundMail;
using Infrastructure.Models;
using Infrastructure.Models.ComplianceRoleRights;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The role standards sync (R17b, spec 2026-12-27-compliance-r17-role-rights-design.md). Enforcement stays on today's
/// flags: the sync writes each worker's effective values into them through R12's writes
/// (<see cref="WorkerFunctionWriter"/>), under R10's worker lock and with R12's refusals, and then stores the worker's
/// own choices from the flags as they landed (a refused cell becomes an own choice). It runs only while the
/// Rolle-rettigheder switch is on: when the switch is turned on, and when a worker's role is saved (Opret, Redigér, the
/// import). "Godkend og overfør" stores its own choices itself (<see cref="ComplianceWorkerFunctionsService"/>).
/// </summary>
public sealed class ComplianceRoleStandardsSync(
    IBackendConfigurationAssignmentWorkerService workers,
    IChemicalInventoryService chemicals,
    BackendConfigurationPnDbContext db,
    IUserService userService,
    IBackendConfigurationLocalizationService localization,
    IEFormCoreService coreHelper,
    TimePlanningPnDbContext timePlanning,
    ILogger<ComplianceRoleStandardsSync> logger)
{
    internal const string AppliedKey = "ComplianceRoleStandardsApplied";
    internal const string RefusedKey = "ComplianceRoleStandardsRefused";
    internal const string BusyKey = "ComplianceRoleStandardsBusy";

    /// <summary>The functions' names in the texts, as the page writes them.</summary>
    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        [WorkerFunctionNames.Adhoc] = "Adhoc", [WorkerFunctionNames.Archive] = "Arkiv", [WorkerFunctionNames.Chemical] = "Kemi"
    };

    private readonly WorkerFunctionWriter writer =
        new(workers, chemicals, db, userService, localization, coreHelper, timePlanning);

    /// <summary>
    /// What a sync would do to one worker: the cells to write (<see cref="Changes"/>, refusals included), the ones R12
    /// would refuse now (<see cref="Refusals"/>), and whether a flag on stays on where the standard is off.
    /// </summary>
    internal sealed record WorkerPlan(DeviceUserModel User, IReadOnlySet<string> Standard,
        List<WorkerFunctionChange> Changes, List<WorkerFunctionRefusal> Refusals, bool KeepsOwnRight)
    {
        /// <summary>The changes R12 lets through now (a plan is one worker's, so the function names them).</summary>
        public IEnumerable<WorkerFunctionChange> Allowed => Changes.Where(c => Refusals.All(r => r.Fn != c.Fn));

        /// <summary>The refusals as the previews show them.</summary>
        public List<RoleRightsRefusal> ShownRefusals =>
            Refusals.Select(x => new RoleRightsRefusal { Fn = x.Fn, Message = x.Message }).ToList();
    }

    /// <summary>
    /// The switch-on plans of the active workers with a role standard (gains only, R17-switchon A). The own choices are
    /// not read: with the switch off they are not read at all, and turning it on stores them afresh from the flags.
    /// </summary>
    internal async Task<List<WorkerPlan>> SwitchOnPlansAsync(List<DeviceUserModel> active, CancellationToken ct)
    {
        var keys = await RoleStandardsChoices.RoleKeysAsync(db, active.Select(x => x.SiteId).ToList(), ct)
            .ConfigureAwait(false);
        var withRole = active.Select(user => (User: user, Standard: RoleStandards.For(keys.GetValueOrDefault(user.SiteId))))
            .Where(x => x.Standard != null).ToList();
        var sets = await writer.FactSetsAsync(withRole.Select(x => x.User.SiteId).ToList(), ct).ConfigureAwait(false);
        return withRole.Select(x => Plan(x.User, before: null, x.Standard!, ownChoices: null, sets)).ToList();
    }

    /// <summary>
    /// Turns the switch on and applies the gains of every active worker's role standard, under R10's worker lock.
    /// Nothing is taken away; a flag on where the standard is off is stored as an own choice.
    /// </summary>
    public Task<RoleStandardsSyncResult> SwitchOnAsync(CancellationToken ct = default) =>
        LockedAsync(async () =>
        {
            await ComplianceRoleRightsSwitch.SetAsync(db, true, ct).ConfigureAwait(false);
            await PendingRoleStandards.ClearAllAsync(db, ct).ConfigureAwait(false);
            var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
            return await RunAsync(await SwitchOnPlansAsync(active, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        });

    /// <summary>
    /// Read before a role save (Opret: <paramref name="siteId"/> null). Null while the switch is off: then the save
    /// changes nothing here, and no profile is read.
    /// </summary>
    public async Task<RoleSave?> BeforeRoleSaveAsync(int? siteId, CancellationToken ct = default)
    {
        if (!await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
        {
            return null;
        }

        if (siteId is not { } id)
        {
            return new RoleSave(null);
        }

        // Marked before the role commits, so a save that dies after it still leaves the old key for the retry.
        var oldKey = await OldRoleKeyAsync(id, ct).ConfigureAwait(false);
        await PendingRoleStandards.MarkAsync(db, id, oldKey, ct).ConfigureAwait(false);
        return new RoleSave(oldKey);
    }

    /// <summary>
    /// The worker's role key before the save, or null (no role, or a new worker). After a sync that did not finish it
    /// is the key the flags still follow, not the role saved since.
    /// </summary>
    public sealed record RoleSave(string? OldRoleKey);

    /// <summary>
    /// After a role save: the functions without an own choice follow the new role's standard (the old standard's
    /// functions go, the new one's come), own choices stay, and a flag changed elsewhere is kept as an own choice. A
    /// worker who had no standard before gets the gains only, as at switch-on. Nothing runs when the role key did not
    /// change or the new role has no standard. Returns the save's notes (what changed, what was refused).
    /// <paramref name="holdsLock"/>: the caller holds R10's worker lock. The role is committed already, so the sync is
    /// not cancellable, and it stays marked pending (<see cref="PendingRoleStandards"/>) until it is done: one that
    /// fails or finds the lock busy runs again on the worker's next role save.
    /// </summary>
    public async Task<List<string>> AfterRoleSaveAsync(RoleSave save, int siteId, bool holdsLock)
    {
        var none = CancellationToken.None;
        // Opret: Before had no site to mark. For Redigér this changes nothing (a mark keeps its first old key).
        await PendingRoleStandards.MarkAsync(db, siteId, save.OldRoleKey, none).ConfigureAwait(false);
        var newKey = await RoleStandardsChoices.RoleKeyOfSiteAsync(db, siteId, none).ConfigureAwait(false);
        if (newKey == save.OldRoleKey || RoleStandards.For(newKey) is not { } after)
        {
            await PendingRoleStandards.ClearAsync(db, siteId, none).ConfigureAwait(false);
            return [];
        }

        Task<RoleStandardsSyncResult> Sync() => RoleChangeAsync(siteId, save.OldRoleKey, after, none);
        RoleStandardsSyncResult result;
        if (holdsLock)
        {
            result = await Sync().ConfigureAwait(false);
        }
        else
        {
            try
            {
                result = await LockedAsync(Sync).ConfigureAwait(false);
            }
            catch (ComplianceRequestException)
            {
                // Opret has saved the worker already: a busy lock must not answer the save as failed (a retry would
                // make a second worker). The standard is applied on the worker's next save; the note says so.
                return [localization.GetString(BusyKey)];
            }
        }

        await PendingRoleStandards.ClearAsync(db, siteId, none).ConfigureAwait(false);
        return Notes(result);
    }

    /// <summary>The role key the worker's flags follow: a pending sync's old key, otherwise the current role's.</summary>
    private async Task<string?> OldRoleKeyAsync(int siteId, CancellationToken ct)
    {
        var (pending, oldKey) = await PendingRoleStandards.TryGetOldKeyAsync(db, siteId, ct).ConfigureAwait(false);
        return pending ? oldKey : await RoleStandardsChoices.RoleKeyOfSiteAsync(db, siteId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What saving <paramref name="roleId"/> on the worker would change (the Redigér dialog shows it). Empty while the
    /// switch is off, when the role does not change, or when the new role has no standard. Writes nothing.
    /// </summary>
    public async Task<RoleChangePreviewModel> RoleChangePreviewAsync(int siteId, int? roleId, CancellationToken ct = default)
    {
        var preview = new RoleChangePreviewModel();
        if (!await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
        {
            return preview;
        }

        var oldKey = await OldRoleKeyAsync(siteId, ct).ConfigureAwait(false);
        var newKey = await RoleStandardsChoices.RoleKeyAsync(db, roleId, ct).ConfigureAwait(false);
        if (newKey == oldKey || RoleStandards.For(newKey) is not { } after)
        {
            return preview;
        }

        var user = (await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false)).FirstOrDefault(x => x.SiteId == siteId);
        if (user == null)
        {
            return preview;
        }

        var plan = await PlanAsync(user, RoleStandards.For(oldKey), after, ct).ConfigureAwait(false);
        preview.Changes = plan.Allowed.ToList();
        preview.Refused = plan.ShownRefusals;
        return preview;
    }

    private async Task<RoleStandardsSyncResult> RoleChangeAsync(int siteId, string? oldKey, IReadOnlySet<string> after,
        CancellationToken ct)
    {
        var user = await writer.ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
        return user == null
            ? new RoleStandardsSyncResult()
            : await RunAsync([await PlanAsync(user, RoleStandards.For(oldKey), after, ct).ConfigureAwait(false)], ct)
                .ConfigureAwait(false);
    }

    private async Task<WorkerPlan> PlanAsync(DeviceUserModel user, IReadOnlySet<string>? before,
        IReadOnlySet<string> after, CancellationToken ct)
    {
        var choices = await WorkerFunctionChoiceStore.LiveAsync(db, [user.SiteId], ct).ConfigureAwait(false);
        var sets = await writer.FactSetsAsync([user.SiteId], ct).ConfigureAwait(false);
        return Plan(user, before, after, choices.GetValueOrDefault(user.SiteId), sets);
    }

    private WorkerPlan Plan(DeviceUserModel user, IReadOnlySet<string>? before, IReadOnlySet<string> after,
        Dictionary<string, bool>? ownChoices, WorkerFunctionWriter.FactSets sets)
    {
        var facts = WorkerFunctionWriter.Facts(user, sets);
        var changes = new List<WorkerFunctionChange>();
        var refusals = new WorkerFunctionsApplyResult();
        foreach (var fn in WorkerFunctionNames.Writable)
        {
            var flag = WorkerFunctionWriter.Value(user, fn);
            bool? ownChoice = ownChoices != null && ownChoices.TryGetValue(fn, out var chosen) ? chosen : null;
            var target = RoleStandards.Target(fn, flag, ownChoice, before, after);
            if (target == flag)
            {
                continue;
            }

            var change = new WorkerFunctionChange { SiteId = user.SiteId, Fn = fn, Value = target };
            changes.Add(change);
            if (WorkerFunctionRules.Lock(fn, target, facts) is { } reason)
            {
                writer.Refuse(refusals, change, reason);
            }
        }

        var keepsOwnRight = WorkerFunctionNames.Writable.Any(fn => WorkerFunctionWriter.Value(user, fn) && !after.Contains(fn));
        return new WorkerPlan(user, after, changes, refusals.Refused, keepsOwnRight);
    }

    /// <summary>
    /// Writes the plans worker by worker in site id order (the writer reads each worker again before its writes), then
    /// stores each worker's own choices from the flags as they landed.
    /// </summary>
    private async Task<RoleStandardsSyncResult> RunAsync(IEnumerable<WorkerPlan> plans, CancellationToken ct)
    {
        var written = new WorkerFunctionsApplyResult();
        var applied = new List<WorkerFunctionChange>();
        foreach (var plan in plans.OrderBy(x => x.User.SiteId))
        {
            var landed = plan.User;
            if (plan.Changes.Count > 0)
            {
                var refusedBefore = written.Refused.Count;
                landed = await writer.ApplyWorkerAsync(plan.User.SiteId, plan.Changes, written, ct).ConfigureAwait(false);
                var refused = written.Refused.Skip(refusedBefore).Select(x => x.Fn).ToHashSet();
                applied.AddRange(plan.Changes.Where(x => !refused.Contains(x.Fn)));
            }

            if (landed != null)
            {
                await WorkerFunctionChoiceStore.RecordAsync(db, landed.SiteId, RoleStandardsChoices.Flags(landed),
                    plan.Standard, userService.UserId, ct).ConfigureAwait(false);
            }
        }

        return new RoleStandardsSyncResult { Applied = applied, Refused = written.Refused };
    }

    /// <summary>"Rollens standard er overført: + Arkiv, − Kemi", and one note per refused cell.</summary>
    private List<string> Notes(RoleStandardsSyncResult result)
    {
        var notes = new List<string>();
        if (result.Applied.Count > 0)
        {
            notes.Add(localization.GetString(AppliedKey,
                string.Join(", ", result.Applied.Select(x => (x.Value ? "+ " : "− ") + Labels[x.Fn]))));
        }

        notes.AddRange(result.Refused.Select(x => localization.GetString(RefusedKey, Labels[x.Fn], x.Message)));
        return notes;
    }

    private Task<T> LockedAsync<T>(Func<Task<T>> work) =>
        InboxNamedLock.RunAsync(db, ComplianceWorkerCoverageService.LockName, work,
            () => throw ComplianceRequestException.Conflict(ComplianceWorkerErrors.Busy), logger);
}
