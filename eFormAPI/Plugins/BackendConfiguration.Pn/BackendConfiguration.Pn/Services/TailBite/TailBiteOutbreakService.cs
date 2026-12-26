/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Outbreaks: list/get, the risk assessment with its rules, follow-up actions, closing and cancelling registrations.
/// Every method needs a tail-bite manager on the property derived from the entity (§7.1), never one the client names.
/// </summary>
public interface ITailBiteOutbreakService
{
    Task<IReadOnlyList<OutbreakSummary>> ListAsync(int callerSiteId, int propertyId, bool openOnly);
    Task<OutbreakDetail> GetAsync(int callerSiteId, int outbreakId);
    Task<OpenOutbreakCount> OpenCountAsync(int callerSiteId, int propertyId);
    // The property's active workers (manager-only), for the responsible picker.
    Task<IReadOnlyList<int>> ListWorkerSiteIdsAsync(int callerSiteId, int propertyId);
    // The same workers with the resigned ones kept and flagged (manager-only): names for past responsibles on the web.
    Task<IReadOnlyList<TailBiteWorkerSite>> ListWorkerSitesAsync(int callerSiteId, int propertyId);
    // The detail of the outbreak an action belongs to (manager-checked); the action RPCs carry no outbreak id.
    Task<OutbreakDetail> GetForActionAsync(int callerSiteId, int actionId);
    Task SaveAssessmentAsync(int callerSiteId, int outbreakId, FactorAnswers answers, IReadOnlyList<ActionInput> newActions);
    Task SetActionDoneAsync(int callerSiteId, int actionId, bool done);
    Task WithdrawActionAsync(int callerSiteId, int actionId, string reason);
    Task ReassignActionAsync(int callerSiteId, int actionId, int responsibleSiteId);
    Task CloseAsync(int callerSiteId, int outbreakId);
    Task CancelRegistrationAsync(int callerSiteId, int registrationId, string reason);
}

/// <remarks>
/// Every write runs under the property lock, which clears the change tracker: entities are re-queried inside the
/// locked work, never carried in from before it. Before the lock only the owning property id is read; a missing id
/// there is refused exactly like a foreign one (<see cref="TailBiteForbiddenException.NotFoundOrNoAccess"/>), so ids
/// cannot be probed. Once the caller is proven a manager of the property, a missing entity is NotFound.
/// </remarks>
public class TailBiteOutbreakService(BackendConfigurationPnDbContext db, ITailBitePropertyLock propertyLock, ITailBiteAccess access,
    TimeProvider clock, IEFormCoreService coreHelper, ITailBiteSnapshotLoader loader, ITailBiteDecisionWriter writer,
    ITailBiteOutbreakNotifier? notifier = null, ILogger<TailBiteOutbreakService>? logger = null) : ITailBiteOutbreakService
{
    private const int MaxTextLength = 1000; // the Description / WithdrawnReason / CancelReason columns
    private const string Removed = Constants.WorkflowStates.Removed;

    // ---------- reading ----------

    public async Task<IReadOnlyList<OutbreakSummary>> ListAsync(int callerSiteId, int propertyId, bool openOnly)
    {
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        return await SummariesAsync(db, propertyId, openOnly);
    }

    /// <summary>
    /// The outbreak list of <see cref="ListAsync"/> without its caller check, for a service that has already checked for an
    /// enabled tail-bite manager of the property (the overview).
    /// </summary>
    internal static async Task<IReadOnlyList<OutbreakSummary>> SummariesAsync(BackendConfigurationPnDbContext db, int propertyId, bool openOnly)
    {
        var outbreaks = await db.TailBiteOutbreaks.AsNoTracking()
            .Where(o => o.PropertyId == propertyId && o.WorkflowState != Removed && (!openOnly || o.ClosedAt == null))
            .OrderByDescending(o => o.OpenedAt).ThenByDescending(o => o.Id).ToListAsync();
        var ids = outbreaks.Select(o => o.Id).ToList();
        var counts = await PigCountsAsync(db, ids);
        var assessments = await db.TailBiteRiskAssessments.AsNoTracking()
            .Where(a => ids.Contains(a.OutbreakId) && a.WorkflowState != Removed)
            .Select(a => new { a.Id, a.OutbreakId }).ToListAsync();
        var assessmentOf = assessments.ToDictionary(a => a.OutbreakId, a => a.Id);
        var assessmentIds = assessments.Select(a => a.Id).ToList();
        var openByAssessment = (await db.TailBiteAssessmentActions.AsNoTracking()
                .Where(a => assessmentIds.Contains(a.AssessmentId) && a.WorkflowState != Removed).Where(IsOpen)
                .Select(a => a.AssessmentId).ToListAsync())
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        return outbreaks.Select(o =>
        {
            var assessed = assessmentOf.TryGetValue(o.Id, out var assessmentId);
            return Summary(o, assessed, assessed ? openByAssessment.GetValueOrDefault(assessmentId) : 0, counts.GetValueOrDefault(o.Id));
        }).ToList();
    }

    // Two COUNTs over the (PropertyId, ClosedAt) index; the second adds a NOT EXISTS on the live assessment.
    public async Task<OpenOutbreakCount> OpenCountAsync(int callerSiteId, int propertyId)
    {
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var openOutbreaks = db.TailBiteOutbreaks.AsNoTracking()
            .Where(o => o.PropertyId == propertyId && o.ClosedAt == null && o.WorkflowState != Removed);
        return new OpenOutbreakCount(
            Open: await openOutbreaks.CountAsync(),
            WithoutAssessment: await openOutbreaks.CountAsync(o =>
                !db.TailBiteRiskAssessments.Any(a => a.OutbreakId == o.Id && a.WorkflowState != Removed)));
    }

    public async Task<OutbreakDetail> GetAsync(int callerSiteId, int outbreakId)
    {
        var propertyId = await PropertyOfOutbreakAsync(outbreakId);
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var o = await db.TailBiteOutbreaks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == outbreakId && x.WorkflowState != Removed)
                ?? throw new TailBiteNotFoundException("Outbreak not found.");
        var assessment = await db.TailBiteRiskAssessments.AsNoTracking()
            .SingleOrDefaultAsync(a => a.OutbreakId == outbreakId && a.WorkflowState != Removed);
        var actions = assessment is null
            ? []
            : await db.TailBiteAssessmentActions.AsNoTracking()
                .Where(a => a.AssessmentId == assessment.Id && a.WorkflowState != Removed).OrderBy(a => a.Id).ToListAsync();
        var registrationIds = await (from link in db.TailBiteOutbreakLinks
                                     join row in db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
                                     where link.OutbreakId == outbreakId && link.WorkflowState != Removed
                                     orderby row.RegistrationId
                                     select row.RegistrationId).Distinct().ToListAsync();
        var counts = await PigCountsAsync(db, [outbreakId]);
        var summary = Summary(o, assessment is not null, actions.Count(IsOpenFunc), counts.GetValueOrDefault(outbreakId));
        return new OutbreakDetail(summary, o.RuleId, o.RuleVersion, registrationIds,
            assessment is null ? null : FactorAnswers.FromAssessment(assessment),
            actions.Select(a => new OutbreakActionDetail(a.Id, a.Factor, a.Description, a.ResponsibleSiteId, a.FollowUpDate,
                a.DoneAt, a.WithdrawnAt)).ToList());
    }

    public async Task<OutbreakDetail> GetForActionAsync(int callerSiteId, int actionId)
    {
        var outbreakId = await (from a in db.TailBiteAssessmentActions.AsNoTracking()
                                join s in db.TailBiteRiskAssessments on a.AssessmentId equals s.Id
                                where a.Id == actionId && a.WorkflowState != Removed && s.WorkflowState != Removed
                                select (int?)s.OutbreakId).SingleOrDefaultAsync()
                         ?? throw TailBiteForbiddenException.NoAccess();
        return await GetAsync(callerSiteId, outbreakId);
    }

    private static OutbreakSummary Summary(TailBiteOutbreak o, bool assessed, int openActions, (int Bitten, int Severe) pigs)
        => new(o.Id, o.PropertyLocationId, o.OpenedAt, assessed, openActions, o.ClosedAt != null, pigs.Bitten, pigs.Severe);

    // Bitten = minor + severe (spec §5). Cancelled registrations stay linked for the audit trail, and imported rows stay
    // linked for the lists, but neither is counted (TailBiteCounting).
    private static async Task<Dictionary<int, (int Bitten, int Severe)>> PigCountsAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> outbreakIds)
    {
        var rows = await TailBiteOutbreakRows.Of(db, outbreakIds).Counted()
            .Select(x => new { x.OutbreakId, x.Row.MinorCount, x.Row.SevereCount }).ToListAsync();
        return rows.GroupBy(r => r.OutbreakId)
            .ToDictionary(g => g.Key, g => (g.Sum(r => r.MinorCount + r.SevereCount), g.Sum(r => r.SevereCount)));
    }

    public async Task<IReadOnlyList<int>> ListWorkerSiteIdsAsync(int callerSiteId, int propertyId)
        => (await ListWorkerSitesAsync(callerSiteId, propertyId)).Where(w => !w.Resigned).Select(w => w.SiteId).ToList();

    public async Task<IReadOnlyList<TailBiteWorkerSite>> ListWorkerSitesAsync(int callerSiteId, int propertyId)
    {
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var siteIds = await db.PropertyWorkers.AsNoTracking()
            .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Removed)
            .Select(pw => pw.WorkerId).Distinct().OrderBy(id => id).ToListAsync();
        if (siteIds.Count == 0) return [];

        // Resigning never removes the PropertyWorker row; the flag lives on the SDK Worker (same filter as the adhoc pickers, #1184).
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDb = core.DbContextHelper.GetDbContext();
        var resigned = (await sdkDb.SiteWorkers
            .Where(sw => sw.SiteId != null && siteIds.Contains(sw.SiteId.Value) && sw.Worker.Resigned)
            .Select(sw => sw.SiteId!.Value).ToListAsync()).ToHashSet();
        return siteIds.Select(id => new TailBiteWorkerSite(id, resigned.Contains(id))).ToList();
    }

    // ---------- assessment ----------

    public Task SaveAssessmentAsync(int callerSiteId, int outbreakId, FactorAnswers a, IReadOnlyList<ActionInput> newActions)
        => OutbreakLockedAsync(callerSiteId, outbreakId, async o =>
        {
            RequireOpen(o);
            await ValidateNewActionsAsync(o, newActions);
            var assessment = await db.TailBiteRiskAssessments.SingleOrDefaultAsync(x => x.OutbreakId == o.Id && x.WorkflowState != Removed);
            var existingActions = assessment is null
                ? []
                : await db.TailBiteAssessmentActions.Where(x => x.AssessmentId == assessment.Id && x.WorkflowState != Removed).ToListAsync();
            var answers = a.ToDictionary();
            RequireActionsForYesFactors(answers, existingActions, newActions);

            var now = clock.GetUtcNow().UtcDateTime;
            assessment = await UpsertAssessmentAsync(assessment, o.Id, a, callerSiteId, now);
            await WithdrawActionsForFactorsNowNoAsync(existingActions, answers, now);
            foreach (var na in newActions)
                await new TailBiteAssessmentAction { AssessmentId = assessment.Id, Factor = na.Factor, Description = na.Description.Trim(),
                    ResponsibleSiteId = na.ResponsibleSiteId, FollowUpDate = na.FollowUpDate }.Create(db);
        });

    private async Task ValidateNewActionsAsync(TailBiteOutbreak o, IReadOnlyList<ActionInput> newActions)
    {
        foreach (var na in newActions)
        {
            if (string.IsNullOrWhiteSpace(na.Description)) throw new TailBiteValidationException("Describe the action.");
            if (na.Description.Trim().Length > MaxTextLength) throw new TailBiteValidationException("The action description is too long.");
            if (na.FollowUpDate == default || na.FollowUpDate.Date < o.OpenedAt.Date)
                throw new TailBiteValidationException("The follow-up date must be set and not before the outbreak opened.");
            await RequireWorkerOnPropertyAsync(o.PropertyId, na.ResponsibleSiteId);
        }
    }

    private static void RequireActionsForYesFactors(IReadOnlyDictionary<TailBiteFactor, bool> answers,
        IReadOnlyList<TailBiteAssessmentAction> existingActions, IReadOnlyList<ActionInput> newActions)
    {
        foreach (var factor in answers.Where(kv => kv.Value).Select(kv => kv.Key))
        {
            var hasLive = existingActions.Any(x => x.Factor == factor && x.WithdrawnAt == null) || newActions.Any(x => x.Factor == factor);
            if (!hasLive) throw new TailBiteValidationException($"'{factor}' is answered yes and needs an action with a responsible person and a date.");
        }
        if (newActions.Any(na => !answers.GetValueOrDefault(na.Factor))) throw new TailBiteValidationException("Actions can only be added to factors answered yes.");
    }

    private async Task<TailBiteRiskAssessment> UpsertAssessmentAsync(TailBiteRiskAssessment? assessment, int outbreakId, FactorAnswers a,
        int siteId, DateTime now)
    {
        var isNew = assessment is null;
        assessment ??= new TailBiteRiskAssessment { OutbreakId = outbreakId };
        (assessment.Water, assessment.Feed, assessment.ActivityMaterial, assessment.Climate, assessment.Health, assessment.Management)
            = (a.Water, a.Feed, a.ActivityMaterial, a.Climate, a.Health, a.Management);
        assessment.AssessedBySiteId = siteId;
        assessment.AssessedAt = now;
        if (isNew) await assessment.Create(db); else await assessment.Update(db);
        return assessment;
    }

    // A revision that turns a Ja into a Nej withdraws that factor's actions (§5), except those already done.
    private async Task WithdrawActionsForFactorsNowNoAsync(IEnumerable<TailBiteAssessmentAction> existingActions,
        IReadOnlyDictionary<TailBiteFactor, bool> answers, DateTime now)
    {
        foreach (var x in existingActions.Where(x => IsOpenFunc(x) && !answers[x.Factor]))
        {
            x.WithdrawnAt = now;
            x.WithdrawnReason = "Svaret ændret til nej";
            await x.Update(db);
        }
    }

    // ---------- actions ----------

    public Task SetActionDoneAsync(int callerSiteId, int actionId, bool done)
        => ActionLockedAsync(callerSiteId, actionId, async (action, _) =>
        {
            RequireActionEditable(action, allowDone: true);
            action.DoneAt = done ? clock.GetUtcNow().UtcDateTime : null;
            action.DoneBySiteId = done ? callerSiteId : null;
            await action.Update(db);
        });

    public Task WithdrawActionAsync(int callerSiteId, int actionId, string reason)
        => ActionLockedAsync(callerSiteId, actionId, async (action, _) =>
        {
            var trimmed = ValidReason(reason);
            if (action.WithdrawnAt != null) return; // idempotent: the first withdrawal and its reason stand
            RequireActionEditable(action, allowDone: false);
            action.WithdrawnAt = clock.GetUtcNow().UtcDateTime;
            action.WithdrawnReason = trimmed;
            await action.Update(db);
        });

    public Task ReassignActionAsync(int callerSiteId, int actionId, int responsibleSiteId)
        => ActionLockedAsync(callerSiteId, actionId, async (action, outbreak) =>
        {
            RequireActionEditable(action, allowDone: false);
            await RequireWorkerOnPropertyAsync(outbreak.PropertyId, responsibleSiteId);
            action.ResponsibleSiteId = responsibleSiteId;
            await action.Update(db);
        });

    // ---------- closing and cancelling ----------

    public Task CloseAsync(int callerSiteId, int outbreakId)
        => OutbreakLockedAsync(callerSiteId, outbreakId, async o =>
        {
            if (o.ClosedAt != null) return;
            var assessment = await db.TailBiteRiskAssessments.SingleOrDefaultAsync(x => x.OutbreakId == o.Id && x.WorkflowState != Removed)
                ?? throw new TailBiteConflictException("Make the risk assessment before closing.");
            var open = await db.TailBiteAssessmentActions.Where(x => x.AssessmentId == assessment.Id && x.WorkflowState != Removed)
                .Where(IsOpen).CountAsync();
            if (open > 0) throw new TailBiteConflictException($"{open} follow-up action(s) are not done or withdrawn.");
            o.ClosedAt = clock.GetUtcNow().UtcDateTime;
            o.ClosedBySiteId = callerSiteId;
            await o.Update(db);
        });

    public async Task CancelRegistrationAsync(int callerSiteId, int registrationId, string reason)
    {
        var propertyId = await db.TailBiteRegistrations.AsNoTracking().Where(r => r.Id == registrationId && r.WorkflowState != Removed)
            .Select(r => (int?)r.PropertyId).SingleOrDefaultAsync()
            ?? throw TailBiteForbiddenException.NoAccess();
        IReadOnlyList<OutbreakOutcome> outcomes = [];
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            outcomes = []; // the lock may retry the work
            var trimmed = ValidReason(reason);
            var reg = await db.TailBiteRegistrations.SingleOrDefaultAsync(r => r.Id == registrationId && r.WorkflowState != Removed)
                      ?? throw new TailBiteNotFoundException("Registration not found.");
            if (reg.CancelledAt != null) return; // idempotent; the first reason stands
            var cancelledAt = clock.GetUtcNow().UtcDateTime;
            reg.CancelledAt = cancelledAt;
            reg.CancelledBySiteId = callerSiteId;
            reg.CancelReason = trimmed;
            await reg.Update(db);
            var closedIds = await CloseOutbreaksNoLongerMetAsync(registrationId, callerSiteId, cancelledAt);
            outcomes = await ReleaseRowsAndReevaluateAsync(propertyId, closedIds);
        });
        await TailBiteRowEvaluation.NotifyOpenedSafelyAsync(notifier, logger, propertyId, outcomes); // after commit
    }

    /// <summary>
    /// A cancel can leave an outbreak with too little behind it (D1). Each open outbreak the registration fed is re-checked
    /// against the rule version that opened it, over the live rows still linked to it; one that no longer fires is closed by
    /// the canceller at the cancel's moment, whatever its assessment and follow-ups. There is no close-reason column: the
    /// closure is traced by its ClosedAt/ClosedBySiteId matching the registration's CancelledAt/CancelledBySiteId and CancelReason.
    /// An outbreak whose rule version cannot be found stays open, unless nothing live is left behind it.
    /// Returns the ids of the outbreaks it closed.
    /// </summary>
    private async Task<IReadOnlyList<int>> CloseOutbreaksNoLongerMetAsync(int registrationId, int callerSiteId, DateTime cancelledAt)
    {
        var fedOutbreakIds = from link in db.TailBiteOutbreakLinks
                             join row in db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
                             where row.RegistrationId == registrationId && link.WorkflowState != Removed
                             select link.OutbreakId;
        var outbreaks = await db.TailBiteOutbreaks
            .Where(o => fedOutbreakIds.Contains(o.Id) && o.ClosedAt == null && o.WorkflowState != Removed).ToListAsync();
        if (outbreaks.Count == 0) return [];

        var ids = outbreaks.Select(o => o.Id).ToList();
        // The rows that count (TailBiteCounting), the same ones PigCountsAsync sums and TailBiteSnapshotLoader feeds the evaluator.
        var liveRowsByOutbreak = (await TailBiteOutbreakRows.Of(db, ids).Counted()
                .Select(x => new { x.OutbreakId, x.Row.Id, LocationId = x.Row.PropertyLocationId, x.Registration.EffectiveAt, x.Row.MinorCount, x.Row.SevereCount })
                .ToListAsync())
            .ToLookup(x => x.OutbreakId, x => new EvalRow(x.Id, x.LocationId, x.EffectiveAt, x.MinorCount, x.SevereCount,
                Cancelled: false, LinkedToClosed: false));

        // The delete of a rule writes a version row too (WorkflowState removed); it repeats the last settings and is left out.
        var ruleIds = outbreaks.Select(o => o.RuleId).Distinct().ToList();
        var ruleVersions = (await db.TailBiteRuleVersions.AsNoTracking()
                .Where(v => ruleIds.Contains(v.TailBiteRuleId) && v.WorkflowState != Removed)
                .OrderByDescending(v => v.Id)
                .Select(v => new EvalRule(v.TailBiteRuleId, v.Version, v.PropertyLocationId, v.MinBittenPigs, v.MinSevere, v.WindowDays, v.CountDepth))
                .ToListAsync())
            .GroupBy(r => (r.Id, r.Version)).ToDictionary(g => g.Key, g => g.First());

        bool StillMet(TailBiteOutbreak o, IReadOnlyCollection<EvalRow> rows)
        {
            if (rows.Count == 0) return false;
            if (!ruleVersions.TryGetValue((o.RuleId, o.RuleVersion), out var rule)) return true; // version not found: leave it open
            return OutbreakEvaluator.FiresInSomeWindow(rule, rows);
        }

        var closedIds = new List<int>();
        foreach (var o in outbreaks)
        {
            if (StillMet(o, liveRowsByOutbreak[o.Id].ToList())) continue;
            o.ClosedAt = cancelledAt;
            o.ClosedBySiteId = callerSiteId;
            await o.Update(db);
            closedIds.Add(o.Id);
        }
        return closedIds;
    }

    /// <summary>
    /// D6: the rows that still count behind an outbreak a cancel closed are released, so they are free to count toward a new
    /// outbreak. Their links are soft-removed (the link versions keep the history); cancelled and imported rows stay linked,
    /// as does everything behind an outbreak closed any other way. The released rows are then evaluated as their
    /// registrations were when they arrived, oldest first, so together with other free rows they can open a new outbreak.
    /// </summary>
    private async Task<IReadOnlyList<OutbreakOutcome>> ReleaseRowsAndReevaluateAsync(int propertyId, IReadOnlyList<int> closedOutbreakIds)
    {
        if (closedOutbreakIds.Count == 0) return [];
        // The counting rule of TailBiteCounting, on tracked links so they can be soft-removed.
        var released = await (from link in db.TailBiteOutbreakLinks
                              join row in db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
                              join reg in db.TailBiteRegistrations on row.RegistrationId equals reg.Id
                              where closedOutbreakIds.Contains(link.OutbreakId) && link.WorkflowState != Removed
                                    && row.WorkflowState != Removed && !row.CountUnknown
                                    && reg.WorkflowState != Removed && reg.CancelledAt == null
                              select new { Link = link, row.RegistrationId, reg.EffectiveAt }).ToListAsync();
        foreach (var x in released)
            await x.Link.Delete(db);

        var outcomes = new List<OutbreakOutcome>();
        foreach (var byRegistration in released.GroupBy(x => (x.RegistrationId, x.EffectiveAt))
                     .OrderBy(g => g.Key.EffectiveAt).ThenBy(g => g.Key.RegistrationId))
        {
            var (registrationId, effectiveAt) = byRegistration.Key;
            // Distinct: one row can sit behind two outbreaks the same cancel closed.
            var rowIds = byRegistration.Select(x => x.Link.RegistrationLocationId).Distinct().ToList();
            outcomes.AddRange(await TailBiteRowEvaluation.EvaluateAsync(db, loader, writer, propertyId, registrationId, effectiveAt, rowIds));
        }
        // A later registration joins the outbreak an earlier one opened: one outcome per outbreak, opened if any pass opened it.
        return outcomes.GroupBy(o => o.OutbreakId).Select(g => new OutbreakOutcome(g.Key, g.Any(o => o.Opened))).ToList();
    }

    // ---------- helpers ----------

    // Internal: the overview counts open follow-ups by the same rule.
    internal static readonly Expression<Func<TailBiteAssessmentAction, bool>> IsOpen = a => a.DoneAt == null && a.WithdrawnAt == null;
    private static readonly Func<TailBiteAssessmentAction, bool> IsOpenFunc = IsOpen.Compile();

    // Every outbreak write: the property must have tail biting switched on, checked again on committed state in the lock.
    private async Task ManagerLockedAsync(int callerSiteId, int propertyId, Func<Task> work)
    {
        await access.RequireEnabledAsync(propertyId);
        await TailBiteManagerLock.RunAsync(propertyLock, access, callerSiteId, propertyId, async () =>
        {
            await access.RequireEnabledAsync(propertyId);
            await work();
        });
    }

    // Property from the outbreak, then manager + lock, then the outbreak re-queried inside the lock.
    private async Task OutbreakLockedAsync(int callerSiteId, int outbreakId, Func<TailBiteOutbreak, Task> work)
    {
        var propertyId = await PropertyOfOutbreakAsync(outbreakId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () => await work(await LiveOutbreakAsync(outbreakId)));
    }

    // Property from action -> assessment -> outbreak, then manager + lock, then the action and its outbreak re-queried
    // inside the lock; changes to an action of a closed outbreak are refused.
    private async Task ActionLockedAsync(int callerSiteId, int actionId, Func<TailBiteAssessmentAction, TailBiteOutbreak, Task> work)
    {
        var propertyId = await PropertyOfActionAsync(actionId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var (action, outbreak) = await LiveActionAsync(actionId);
            RequireOpen(outbreak);
            await work(action, outbreak);
        });
    }

    private async Task<int> PropertyOfOutbreakAsync(int outbreakId)
        => await db.TailBiteOutbreaks.AsNoTracking().Where(o => o.Id == outbreakId && o.WorkflowState != Removed)
               .Select(o => (int?)o.PropertyId).SingleOrDefaultAsync()
           ?? throw TailBiteForbiddenException.NoAccess();

    private async Task<int> PropertyOfActionAsync(int actionId)
        => await (from a in db.TailBiteAssessmentActions.AsNoTracking()
                  join s in db.TailBiteRiskAssessments on a.AssessmentId equals s.Id
                  join o in db.TailBiteOutbreaks on s.OutbreakId equals o.Id
                  where a.Id == actionId && a.WorkflowState != Removed && s.WorkflowState != Removed && o.WorkflowState != Removed
                  select (int?)o.PropertyId).SingleOrDefaultAsync()
           ?? throw TailBiteForbiddenException.NoAccess();

    private async Task<TailBiteOutbreak> LiveOutbreakAsync(int outbreakId)
        => await db.TailBiteOutbreaks.SingleOrDefaultAsync(o => o.Id == outbreakId && o.WorkflowState != Removed)
           ?? throw new TailBiteNotFoundException("Outbreak not found.");

    private async Task<(TailBiteAssessmentAction Action, TailBiteOutbreak Outbreak)> LiveActionAsync(int actionId)
    {
        var action = await db.TailBiteAssessmentActions.SingleOrDefaultAsync(a => a.Id == actionId && a.WorkflowState != Removed)
                     ?? throw new TailBiteNotFoundException("Action not found.");
        var outbreakId = await db.TailBiteRiskAssessments.Where(s => s.Id == action.AssessmentId && s.WorkflowState != Removed)
            .Select(s => (int?)s.OutbreakId).SingleOrDefaultAsync()
            ?? throw new TailBiteNotFoundException("Action not found.");
        return (action, await LiveOutbreakAsync(outbreakId));
    }

    private static void RequireOpen(TailBiteOutbreak o)
    {
        if (o.ClosedAt != null) throw new TailBiteConflictException("The outbreak is closed.");
    }

    // A withdrawn action is final; a done one can still be reopened (allowDone) but not withdrawn or reassigned.
    private static void RequireActionEditable(TailBiteAssessmentAction action, bool allowDone)
    {
        if (action.WithdrawnAt != null) throw new TailBiteConflictException("The action is withdrawn.");
        if (!allowDone && action.DoneAt != null) throw new TailBiteConflictException("The action is already done.");
    }

    private async Task RequireWorkerOnPropertyAsync(int propertyId, int siteId)
    {
        if (!await db.PropertyWorkers.AnyAsync(pw => pw.PropertyId == propertyId && pw.WorkerId == siteId && pw.WorkflowState != Removed))
            throw new TailBiteValidationException("The responsible person must be a worker on this property.");
    }

    private static string ValidReason(string reason)
    {
        var trimmed = reason?.Trim() ?? "";
        if (trimmed.Length == 0) throw new TailBiteValidationException("A reason is required.");
        if (trimmed.Length > MaxTextLength) throw new TailBiteValidationException("The reason is too long.");
        return trimmed;
    }
}
