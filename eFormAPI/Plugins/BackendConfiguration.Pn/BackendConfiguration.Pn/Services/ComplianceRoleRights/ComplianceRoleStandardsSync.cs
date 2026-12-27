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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.TimePlanningBase.Infrastructure.Data;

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
    /// Nothing is taken away; a flag on where the standard is off is stored as an own choice. A PUT while the switch is
    /// on already changes nothing.
    /// </summary>
    public Task<RoleStandardsSyncResult> SwitchOnAsync(CancellationToken ct = default) =>
        LockedAsync(async () =>
        {
            // A PUT while the switch is on already gives nothing: switch-on does not read own choices, so running it
            // again would give back a function an admin has taken away since.
            if (await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
            {
                return new RoleStandardsSyncResult();
            }

            await ComplianceRoleRightsSwitch.SetAsync(db, true, ct).ConfigureAwait(false);
            var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
            return await RunAsync(await SwitchOnPlansAsync(active, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        });

    /// <summary>Tests only: runs inside the role save's transaction, right before it commits.</summary>
    internal Func<Task>? BeforeRoleCommitForTests { get; set; }

    /// <summary>
    /// A role save (Opret, Redigér, the import) with the standards sync. <paramref name="saveProfile"/> writes the
    /// worker's profile, the role included. With the switch off, or when the role key does not change, or when the new
    /// role has no standard, it is only that save, and nothing else is read. Otherwise the functions without an own
    /// choice follow the new role's standard: the old standard's functions go, the new one's come. Own choices stay,
    /// and a flag changed elsewhere is kept as an own choice. A worker with no standard before gets the gains only, as
    /// at switch-on.
    /// <para>The flags are written through R12's writes, which cannot join one transaction with the role. Arkiv goes
    /// through UpdateDeviceUser (the SDK's database), Adhoc through the assignment Update (the SDK's eForm deploys), and
    /// Kemi through Kemi's own transaction. So the order is what keeps a failure safe, with fewer rights and never
    /// more:</para>
    /// <list type="number">
    /// <item>The revokes are written.</item>
    /// <item>One transaction commits the profile (the role) and the own choices.</item>
    /// <item>The grants are written.</item>
    /// </list>
    /// <para>If the save fails before the commit, the old role stays and only revokes have landed. The next save plans
    /// again from the committed role and the own choices, and reaches the same result. If a grant does not land after
    /// the commit, it stays off and becomes an own choice, and the save's notes name it.</para>
    /// <para><paramref name="holdsLock"/>: the caller holds R10's worker lock. Returns the profile and the save's notes
    /// (what changed, what was refused).</para>
    /// </summary>
    public async Task<(WorkerProfile Profile, List<string> Notes)> SaveRoleAsync(int siteId, int? newRoleId,
        Func<Task<WorkerProfile>> saveProfile, bool holdsLock, CancellationToken ct = default)
    {
        if (await RoleChangeOrNullAsync(siteId, newRoleId, ct).ConfigureAwait(false) is not var (oldKey, after))
        {
            return (await saveProfile().ConfigureAwait(false), []);
        }

        Task<(WorkerProfile, List<string>)> Save() => RoleChangeAsync(siteId, oldKey, after, saveProfile, ct);
        return holdsLock
            ? await Save().ConfigureAwait(false)
            : await InboxNamedLock.RunAsync(db, ComplianceWorkerCoverageService.LockName, Save,
                // Opret has created the worker already: a busy lock must not fail the save (a retry would make a
                // second worker). The role is saved without its standard (fewer rights), and the note says so.
                async () => (await saveProfile().ConfigureAwait(false), [localization.GetString(BusyKey)]),
                logger).ConfigureAwait(false);
    }

    /// <summary>
    /// The worker's committed role key and the standard of <paramref name="roleId"/>, or null while the switch is off,
    /// when the role key does not change, or when the new role has no standard.
    /// </summary>
    private async Task<(string? OldKey, IReadOnlySet<string> After)?> RoleChangeOrNullAsync(int siteId, int? roleId,
        CancellationToken ct)
    {
        if (!await ComplianceRoleRightsSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
        {
            return null;
        }

        var oldKey = await RoleStandardsChoices.RoleKeyOfSiteAsync(db, siteId, ct).ConfigureAwait(false);
        var newKey = await RoleStandardsChoices.RoleKeyAsync(db, roleId, ct).ConfigureAwait(false);
        return newKey == oldKey || RoleStandards.For(newKey) is not { } after ? null : (oldKey, after);
    }

    /// <summary>
    /// What saving <paramref name="roleId"/> on the worker would change (the Redigér dialog shows it). Empty while the
    /// switch is off, when the role does not change, or when the new role has no standard. Writes nothing.
    /// </summary>
    public async Task<RoleChangePreviewModel> RoleChangePreviewAsync(int siteId, int? roleId, CancellationToken ct = default)
    {
        var preview = new RoleChangePreviewModel();
        if (await RoleChangeOrNullAsync(siteId, roleId, ct).ConfigureAwait(false) is not var (oldKey, after))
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

    private async Task<(WorkerProfile, List<string>)> RoleChangeAsync(int siteId, string? oldKey,
        IReadOnlySet<string> after, Func<Task<WorkerProfile>> saveProfile, CancellationToken ct)
    {
        var user = await writer.ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
        if (user == null)
        {
            return (await saveProfile().ConfigureAwait(false), []);
        }

        var plan = await PlanAsync(user, RoleStandards.For(oldKey), after, ct).ConfigureAwait(false);
        var result = new WorkerFunctionsApplyResult();
        var applied = new List<WorkerFunctionChange>();

        // 1. The revokes, before the role commits. A failure from here on leaves fewer rights, never more.
        var landed = await WriteAsync(siteId, plan.Changes.Where(x => !x.Value).ToList(), result, applied, ct)
            .ConfigureAwait(false) ?? user;

        // 2. One transaction holds the role and the own choices as they will be once the grants have landed.
        var grants = plan.Changes.Where(x => x.Value).ToList();
        var expected = RoleStandardsChoices.Flags(landed);
        foreach (var grant in plan.Allowed.Where(x => x.Value))
        {
            expected[grant.Fn] = true;
        }

        var profile = await InTransactionAsync(async () =>
        {
            var saved = await saveProfile().ConfigureAwait(false);
            await WorkerFunctionChoiceStore.RecordAsync(db, siteId, expected, after, userService.UserId, ct)
                .ConfigureAwait(false);
            if (BeforeRoleCommitForTests != null)
            {
                await BeforeRoleCommitForTests().ConfigureAwait(false);
            }

            return saved;
        }).ConfigureAwait(false);

        // 3. The grants, after the commit. A grant that does not land stays off and becomes an own choice.
        DeviceUserModel? final;
        try
        {
            final = await WriteAsync(siteId, grants, result, applied, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "R17b: the role standard's grants for site {SiteId} did not land", siteId);
            foreach (var grant in grants.Where(x => applied.All(a => a.Fn != x.Fn) && result.Refused.All(r => r.Fn != x.Fn)))
            {
                writer.Refuse(result, grant, ComplianceWorkerErrors.FunctionsNotApplied);
            }

            final = await writer.ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false);
        }

        if (final != null && WorkerFunctionNames.Writable.Any(fn => WorkerFunctionWriter.Value(final, fn) != expected[fn]))
        {
            await WorkerFunctionChoiceStore.RecordAsync(db, siteId, RoleStandardsChoices.Flags(final), after,
                userService.UserId, ct).ConfigureAwait(false);
        }

        return (profile, Notes(new RoleStandardsSyncResult { Applied = applied, Refused = result.Refused }));
    }

    /// <summary>R12's writes of one worker's cells; the ones that land join <paramref name="applied"/>.</summary>
    private async Task<DeviceUserModel?> WriteAsync(int siteId, List<WorkerFunctionChange> cells,
        WorkerFunctionsApplyResult result, List<WorkerFunctionChange> applied, CancellationToken ct)
    {
        return cells.Count == 0
            ? await writer.ActiveWorkerOrNullAsync(siteId).ConfigureAwait(false)
            : await ApplyCellsAsync(siteId, cells, result, applied, ct).ConfigureAwait(false);
    }

    private async Task<DeviceUserModel?> ApplyCellsAsync(int siteId, List<WorkerFunctionChange> cells,
        WorkerFunctionsApplyResult result, List<WorkerFunctionChange> applied, CancellationToken ct)
    {
        var refusedBefore = result.Refused.Count;
        var landed = await writer.ApplyWorkerAsync(siteId, cells, result, ct).ConfigureAwait(false);
        var refused = result.Refused.Skip(refusedBefore).Select(x => x.Fn).ToHashSet();
        applied.AddRange(cells.Where(x => !refused.Contains(x.Fn)));
        return landed;
    }

    /// <summary>
    /// One unit of work in a transaction inside the execution strategy (the plugin's context retries on failure),
    /// as Kemi's InTransactionAsync: a retry clears the change tracker and runs the whole unit again.
    /// </summary>
    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work)
    {
        var attempt = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempt++ > 0)
            {
                db.ChangeTracker.Clear();
            }

            await using var transaction = await db.Database.BeginTransactionAsync().ConfigureAwait(false);
            var result = await work().ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
            return result;
        }).ConfigureAwait(false);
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
    /// The switch-on writer: the plans worker by worker in site id order (the writer reads each worker again before its
    /// writes), then each worker's own choices from the flags as they landed. A worker whose writes fail is logged and
    /// refused, its own choices are stored from a fresh read, and the next worker runs: switch-on only gives, so a
    /// failure leaves fewer rights.
    /// </summary>
    private async Task<RoleStandardsSyncResult> RunAsync(List<WorkerPlan> plans, CancellationToken ct)
    {
        var written = new WorkerFunctionsApplyResult();
        var applied = new List<WorkerFunctionChange>();
        foreach (var plan in plans.OrderBy(x => x.User.SiteId))
        {
            DeviceUserModel? landed;
            try
            {
                landed = plan.Changes.Count == 0
                    ? plan.User
                    : await ApplyCellsAsync(plan.User.SiteId, plan.Changes, written, applied, ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.LogError(e, "R17b: the switch-on gains for site {SiteId} did not land", plan.User.SiteId);
                foreach (var change in plan.Changes.Where(x =>
                             applied.All(a => a.SiteId != x.SiteId || a.Fn != x.Fn)
                             && written.Refused.All(r => r.SiteId != x.SiteId || r.Fn != x.Fn)))
                {
                    writer.Refuse(written, change, ComplianceWorkerErrors.FunctionsNotApplied);
                }

                landed = await writer.ActiveWorkerOrNullAsync(plan.User.SiteId).ConfigureAwait(false);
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
