using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Calendar = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;
using Planning = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

#nullable enable

/// <summary>
/// Finds the earlier rounds of a task that count and the fields each of them has, and from that the fields a
/// round leaves out. Everything is read once per call: the rows, the exceptions, the cases and their left-out
/// fields.
/// <para>
/// A round counts if its row is live, or removed with a completed case, or it has no row and the catch-up or the
/// calendar will still create it. A deleted round and a withdrawn one do not count. A round with a case has the
/// fields its case has; any other round has the fields the due rule gives it.
/// </para>
/// <para>
/// A field is in a round when it and every group above it are due: a left-out group leaves its fields out, as
/// the SDK does when it reads and writes a case.
/// </para>
/// </summary>
public class RoundFieldsService(
    BackendConfigurationPnDbContext backendConfigurationPnDbContext,
    ItemsPlanningPnDbContext itemsPlanningPnDbContext,
    IEFormCoreService coreHelper,
    ILogger<RoundFieldsService> logger,
    TimeProvider? timeProvider = null) : IRoundFieldsService
{
    private const int CompletedStatus = 100;

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    private enum RowRank { Live, Completed, Withdrawn }

    /// <summary>
    /// One query for a task without frequencies: is there a live field with a frequency on the form or on a
    /// checklist up to two levels below it. The setting is read only when there is.
    /// </summary>
    public async Task<bool> UsesFrequencies(AreaRulePlanning arp, int eformId, CancellationToken ct = default)
    {
        if (!arp.ComplianceEnabled) return false;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var anyFrequency = await sdk.Fields.AsNoTracking()
            .AnyAsync(x => x.FrequencyUnit != null && x.WorkflowState != Constants.WorkflowStates.Removed
                           && (x.CheckListId == eformId || x.CheckList.ParentId == eformId
                               || x.CheckList.Parent.ParentId == eformId), ct)
            .ConfigureAwait(false);
        return anyFrequency
               && await core.GetSdkSetting(Settings.skipCloudDeploy).ConfigureAwait(false) == "true";
    }

    public async Task<IReadOnlyCollection<int>> GetExcludedFieldIds(AreaRulePlanning arp, int eformId,
        DateTime originalDate, CancellationToken ct = default)
    {
        return await UsesFrequencies(arp, eformId, ct).ConfigureAwait(false)
            ? await ExcludedFieldIdsAsync(arp, eformId, originalDate, ct).ConfigureAwait(false)
            : [];
    }

    /// <summary>The round's fields by the due rule, after the counted rounds before it.</summary>
    private async Task<IReadOnlyCollection<int>> ExcludedFieldIdsAsync(AreaRulePlanning arp, int eformId,
        DateTime originalDate, CancellationToken ct)
    {
        var history = await LoadAsync(arp, eformId, ct).ConfigureAwait(false);
        if (history == null) return [];
        var target = originalDate.Date;
        var earlier = history.FieldsOfCountedRounds(history.RoundDates(target.AddDays(-1)));
        return history.FrequencyFields.Where(f => !history.InRound(f.Id, target, earlier)).Select(f => f.Id)
            .ToList();
    }

    public async Task ApplyToCase(AreaRulePlanning arp, int eformId, int sdkCaseId, DateTime originalDate,
        CancellationToken ct = default)
    {
        var writing = false;
        try
        {
            if (!await UsesFrequencies(arp, eformId, ct).ConfigureAwait(false)) return;
            var excluded = await ExcludedFieldIdsAsync(arp, eformId, originalDate, ct).ConfigureAwait(false);
            if (excluded.Count == 0) return;
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            writing = true;
            await core.CaseExcludeFields(sdkCaseId, excluded).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The caller asked to stop; a write it interrupted must not leave part of the form out.
            if (writing) await KeepWholeFormAsync(sdkCaseId).ConfigureAwait(false);
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e,
                "Could not work out the fields due for AreaRulePlanning {ArpId}, round {OriginalDate}, case {CaseId}; the case keeps the whole form",
                arp.Id, originalDate.ToString("yyyy-MM-dd"), sdkCaseId);
            if (writing) await KeepWholeFormAsync(sdkCaseId).ConfigureAwait(false);
        }
    }

    public async Task RecalculateOpenRounds(AreaRulePlanning arp, int eformId, CancellationToken ct = default)
    {
        if (!await UsesFrequencies(arp, eformId, ct).ConfigureAwait(false)) return;
        var history = await LoadAsync(arp, eformId, ct).ConfigureAwait(false);
        if (history == null) return;

        var openByDate = history.Rows
            .Where(r => r.Row.WorkflowState != Constants.WorkflowStates.Removed && history.Cases.TryGetValue(
                r.Row.MicrotingSdkCaseId, out var c) && c.Status != CompletedStatus)
            .GroupBy(r => r.OriginalDate)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Row.MicrotingSdkCaseId).Distinct().ToList());
        if (openByDate.Count == 0) return;

        // Each open case keeps only the exclusions of fields still not in its round, so every case of a round
        // gains what it misses, whatever the other cases of that round have.
        var writes = new Dictionary<int, List<int>>();
        history.FieldsOfCountedRounds(history.RoundDates(openByDate.Keys.Max()), (date, fields, earlier) =>
        {
            if (!openByDate.TryGetValue(date, out var caseIds)) return null;
            foreach (var caseId in caseIds)
            {
                if (!history.Excluded.TryGetValue(caseId, out var excluded)) continue;
                var kept = excluded.Where(id => !history.InRound(id, date, earlier)).ToList();
                if (kept.Count < excluded.Count) writes[caseId] = kept;
            }

            return fields.Union(history.DueFields(date, earlier)).ToHashSet();
        });

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        foreach (var (caseId, kept) in writes)
        {
            await core.CaseExcludeFields(caseId, kept).ConfigureAwait(false);
        }
    }

    public async Task<DateTime> ToOriginalDate(AreaRulePlanning arp, int eformId, DateTime shownDate,
        CancellationToken ct = default)
    {
        if (!await NeedsOriginalDatesAsync(arp, eformId, null, ct).ConfigureAwait(false)) return shownDate;
        var moves = Moves(await ExceptionsAsync(arp, ct).ConfigureAwait(false));
        return moves.TryGetValue(shownDate.Date, out var originalDate) ? originalDate : shownDate;
    }

    public async Task<Compliance?> FindRow(AreaRulePlanning arp, int eformId, DateTime originalDate,
        CancellationToken ct = default)
    {
        var rows = await RowsAsync(arp, ct).ConfigureAwait(false);
        List<Compliance> matching;
        Dictionary<int, CaseInfo> cases;
        if (await NeedsOriginalDatesAsync(arp, eformId, rows, ct).ConfigureAwait(false))
        {
            cases = await CasesAsync(rows, ct).ConfigureAwait(false);
            var moves = Moves(await ExceptionsAsync(arp, ct).ConfigureAwait(false));
            matching = RowsWithOriginalDates(rows, moves, cases).Where(x => x.OriginalDate == originalDate.Date)
                .Select(x => x.Row).ToList();
        }
        else
        {
            // As today: a row is found on its Deadline. Cases are read only to choose between several rows.
            matching = rows.Where(x => x.Deadline.Date == originalDate.Date).ToList();
            cases = matching.Count > 1
                ? await CasesAsync(matching, ct).ConfigureAwait(false)
                : new Dictionary<int, CaseInfo>();
        }

        var best = PickBest(matching, cases);
        return best == null
            ? null
            : await backendConfigurationPnDbContext.Compliances.FirstAsync(x => x.Id == best.Id, ct)
                .ConfigureAwait(false);
    }

    /// <summary>FindRow's rule for every date at once: the rows, moves and cases are read once. Untracked.</summary>
    async Task<IReadOnlyDictionary<DateTime, Compliance>> IRoundFieldsService.FindRows(AreaRulePlanning arp,
        int eformId, IReadOnlyCollection<DateTime> originalDates, CancellationToken ct)
    {
        var wanted = originalDates.Select(x => x.Date).ToHashSet();
        var rows = await RowsAsync(arp, ct).ConfigureAwait(false);
        List<IGrouping<DateTime, Compliance>> matching;
        Dictionary<int, CaseInfo> cases;
        if (await NeedsOriginalDatesAsync(arp, eformId, rows, ct).ConfigureAwait(false))
        {
            cases = await CasesAsync(rows, ct).ConfigureAwait(false);
            var moves = Moves(await ExceptionsAsync(arp, ct).ConfigureAwait(false));
            matching = RowsWithOriginalDates(rows, moves, cases).Where(x => wanted.Contains(x.OriginalDate))
                .GroupBy(x => x.OriginalDate, x => x.Row).ToList();
        }
        else
        {
            matching = rows.Where(x => wanted.Contains(x.Deadline.Date)).GroupBy(x => x.Deadline.Date).ToList();
            cases = await CasesAsync(matching.Where(g => g.Skip(1).Any()).SelectMany(g => g), ct)
                .ConfigureAwait(false);
        }

        return matching.ToDictionary(g => g.Key, g => PickBest(g, cases)!);
    }

    // ------------------------------------------------------------------ reading the history

    /// <summary>
    /// Whether rounds are found by their original dates: the task uses frequencies, or one of its rows has an
    /// OriginalDate (written while it did). <paramref name="rows"/> saves a query when the caller has them.
    /// </summary>
    private async Task<bool> NeedsOriginalDatesAsync(AreaRulePlanning arp, int eformId,
        IReadOnlyCollection<Compliance>? rows, CancellationToken ct)
    {
        if (await UsesFrequencies(arp, eformId, ct).ConfigureAwait(false)) return true;
        return rows?.Any(x => x.OriginalDate != null)
               ?? await backendConfigurationPnDbContext.Compliances.AsNoTracking()
                   .AnyAsync(x => x.PlanningId == arp.ItemPlanningId && x.OriginalDate != null, ct)
                   .ConfigureAwait(false);
    }

    /// <summary>The task's history, or null when its planning is gone.</summary>
    private async Task<History?> LoadAsync(AreaRulePlanning arp, int eformId, CancellationToken ct)
    {
        var planning = await itemsPlanningPnDbContext.Plannings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId, ct).ConfigureAwait(false);
        if (planning == null) return null;

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var formIds = await FormIdsAsync(sdk, eformId, ct).ConfigureAwait(false);
        var fields = await sdk.Fields.AsNoTracking()
            .Where(x => formIds.Contains(x.CheckListId) && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.Id, x.ParentFieldId, x.CreatedAt, x.FrequencyUnit, x.FrequencyEvery })
            .ToListAsync(ct).ConfigureAwait(false);
        var fieldIds = fields.Select(x => (int?)x.Id).ToList();
        var versions = (await sdk.FieldVersions.AsNoTracking()
                .Where(x => fieldIds.Contains(x.FieldId))
                .Select(x => new { x.Id, FieldId = x.FieldId!.Value, x.UpdatedAt, x.FrequencyUnit, x.FrequencyEvery })
                .ToListAsync(ct).ConfigureAwait(false))
            .OrderBy(x => x.Id)
            .ToLookup(x => x.FieldId, x => new FrequencyVersion(x.UpdatedAt, x.FrequencyUnit, x.FrequencyEvery));
        var frequencyFields = fields
            .Select(x => new FormField(x.Id, x.CreatedAt, new FrequencyVersion(null, x.FrequencyUnit, x.FrequencyEvery),
                versions[x.Id].ToList()))
            .Where(x => x.Current.Unit != null || x.Versions.Any(v => v.Unit != null))
            .ToList();

        var rows = await RowsAsync(arp, ct).ConfigureAwait(false);
        var exceptions = await ExceptionsAsync(arp, ct).ConfigureAwait(false);
        var cases = await CasesAsync(rows, ct).ConfigureAwait(false);
        var excluded = cases.Count == 0
            ? new Dictionary<int, HashSet<int>>()
            : await core.CaseExcludedFieldsRead(cases.Keys.ToList()).ConfigureAwait(false);

        return new History(planning, arp, frequencyFields, fields.ToDictionary(x => x.Id, x => x.ParentFieldId),
            RowsWithOriginalDates(rows, Moves(exceptions), cases), exceptions, cases, excluded,
            _clock.GetUtcNow().UtcDateTime.Date);
    }

    private Task<List<Compliance>> RowsAsync(AreaRulePlanning arp, CancellationToken ct) =>
        backendConfigurationPnDbContext.Compliances.AsNoTracking()
            .Where(x => x.PlanningId == arp.ItemPlanningId)
            .ToListAsync(ct);

    /// <summary>The task's live exceptions: moves, deletes and the anchors "this and following" leaves.</summary>
    private Task<List<CalendarOccurrenceException>> ExceptionsAsync(AreaRulePlanning arp, CancellationToken ct) =>
        backendConfigurationPnDbContext.CalendarOccurrenceExceptions.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == arp.Id && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync(ct);

    /// <summary>Live moves of one round, by the day they end on: shown date → original date.</summary>
    private static Dictionary<DateTime, DateTime> Moves(IEnumerable<CalendarOccurrenceException> exceptions) =>
        exceptions
            .Where(x => !x.IsDeleted && x.NewDate != null && x.NewDate.Value.Date != x.OriginalDate.Date)
            .OrderBy(x => x.Id)
            .GroupBy(x => x.NewDate!.Value.Date)
            .ToDictionary(g => g.Key, g => g.First().OriginalDate.Date);

    /// <summary>
    /// A row's original date is its OriginalDate. When that is null (made before the task had frequencies), it is
    /// the original date of the round moved onto its Deadline, if there is one and no other row of that round is
    /// on that date; otherwise its Deadline. A withdrawn row is not the round's row, so it does not stop the
    /// match: the round's rows are then ranked live, completed, withdrawn, as for any round.
    /// </summary>
    private static List<DatedRow> RowsWithOriginalDates(List<Compliance> rows, Dictionary<DateTime, DateTime> moves,
        IReadOnlyDictionary<int, CaseInfo> cases)
    {
        var directDates = rows.Where(x => Rank(x, cases) != RowRank.Withdrawn)
            .Select(x => (x.OriginalDate ?? x.Deadline).Date).ToHashSet();
        return rows.Select(row =>
        {
            if (row.OriginalDate != null) return new DatedRow(row, row.OriginalDate.Value.Date);
            var deadline = row.Deadline.Date;
            return moves.TryGetValue(deadline, out var movedFrom) && !directDates.Contains(movedFrom)
                ? new DatedRow(row, movedFrom)
                : new DatedRow(row, deadline);
        }).ToList();
    }

    /// <summary>
    /// <see cref="FindRow"/>'s rule for all rows of one task at once: each row's original date, by row id.
    /// <paramref name="exceptions"/> are the task's live exceptions; <paramref name="caseStatuses"/> the status of
    /// the cases the rows point at (a missing case counts as not completed).
    /// </summary>
    internal static Dictionary<int, DateTime> OriginalDatesOf(List<Compliance> rows,
        IEnumerable<CalendarOccurrenceException> exceptions, IReadOnlyDictionary<int, int?> caseStatuses) =>
        RowsWithOriginalDates(rows, Moves(exceptions),
                caseStatuses.ToDictionary(x => x.Key, x => new CaseInfo(x.Value, null)))
            .ToDictionary(x => x.Row.Id, x => x.OriginalDate);

    private async Task<Dictionary<int, CaseInfo>> CasesAsync(IEnumerable<Compliance> rows, CancellationToken ct)
    {
        var caseIds = rows.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
        if (caseIds.Count == 0) return new Dictionary<int, CaseInfo>();
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Cases.AsNoTracking().Where(x => caseIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new CaseInfo(x.Status, x.CreatedAt), ct).ConfigureAwait(false);
    }

    /// <summary>The form and every checklist below it.</summary>
    private static async Task<List<int?>> FormIdsAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdk,
        int eformId, CancellationToken ct)
    {
        var all = new List<int> { eformId };
        var level = all.ToList();
        while (level.Count > 0)
        {
            var parents = level.Select(x => (int?)x).ToList();
            level = await sdk.CheckLists.AsNoTracking().Where(x => parents.Contains(x.ParentId))
                .Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
            level = level.Except(all).ToList();
            all.AddRange(level);
        }

        return all.Select(x => (int?)x).ToList();
    }

    private static RowRank Rank(Compliance row, IReadOnlyDictionary<int, CaseInfo> cases) =>
        row.WorkflowState != Constants.WorkflowStates.Removed ? RowRank.Live
        : cases.TryGetValue(row.MicrotingSdkCaseId, out var c) && c.Status == CompletedStatus ? RowRank.Completed
        : RowRank.Withdrawn;

    /// <summary>The round's row among several: live first, then completed, then withdrawn; the oldest first.</summary>
    private static Compliance? PickBest(IEnumerable<Compliance> rows, IReadOnlyDictionary<int, CaseInfo> cases) =>
        rows.OrderBy(x => Rank(x, cases)).ThenBy(x => x.Id).FirstOrDefault();

    /// <summary>After a write that failed or was cancelled, take back whatever part of it was saved.</summary>
    private async Task KeepWholeFormAsync(int sdkCaseId)
    {
        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await core.CaseExcludeFields(sdkCaseId, []).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not give case {CaseId} back its whole form", sdkCaseId);
        }
    }

    // ------------------------------------------------------------------ the rounds

    private sealed record FrequencyVersion(DateTime? SavedAt, FieldFrequencyUnit? Unit, int? Every);

    private sealed record FormField(int Id, DateTime? CreatedAt, FrequencyVersion Current,
        List<FrequencyVersion> Versions)
    {
        /// <summary>
        /// The latest version saved before the round's date at 00:00 UTC; for an older round the first version;
        /// with no history the field itself.
        /// </summary>
        public FrequencyVersion InForceOn(DateTime originalDate) =>
            Versions.LastOrDefault(v => v.SavedAt < originalDate.Date) ?? Versions.FirstOrDefault() ?? Current;
    }

    private sealed record CaseInfo(int? Status, DateTime? CreatedAt);

    private sealed record DatedRow(Compliance Row, DateTime OriginalDate);

    private sealed class History
    {
        private readonly Planning _planning;
        private readonly AreaRulePlanning _arp;
        private readonly Dictionary<int, int?> _parents;
        private readonly Dictionary<int, FormField> _frequencyFieldsById;
        private readonly HashSet<DateTime> _deleted;
        private readonly HashSet<DateTime> _keptExceptionDates;
        private readonly ILookup<DateTime, DatedRow> _rowsByDate;
        private readonly HashSet<DateTime> _daysWithRow;
        private readonly DateTime _today;
        private readonly FieldCycle _cycle;

        public History(Planning planning, AreaRulePlanning arp, List<FormField> frequencyFields,
            Dictionary<int, int?> parents, List<DatedRow> rows, List<CalendarOccurrenceException> exceptions,
            Dictionary<int, CaseInfo> cases, Dictionary<int, HashSet<int>> excluded, DateTime today)
        {
            _planning = planning;
            _arp = arp;
            FrequencyFields = frequencyFields;
            _frequencyFieldsById = frequencyFields.ToDictionary(x => x.Id);
            _parents = parents;
            Rows = rows;
            Cases = cases;
            Excluded = excluded;
            _today = today;
            _deleted = exceptions.Where(x => x.IsDeleted).Select(x => x.OriginalDate.Date).ToHashSet();
            _keptExceptionDates = exceptions.Where(x => !x.IsDeleted).Select(x => x.OriginalDate.Date).ToHashSet();
            _rowsByDate = rows.ToLookup(x => x.OriginalDate);
            // The catch-up leaves a day alone when any row is on it, by OriginalDate ?? Deadline.
            _daysWithRow = rows.Select(x => (x.Row.OriginalDate ?? x.Row.Deadline).Date).ToHashSet();

            var taskStart = planning.StartDate.Date;
            var cycleApplies = arp.FieldCycleStartDate != null
                               && arp.FieldCycleForStartDate?.Date == taskStart;
            _cycle = cycleApplies
                ? new FieldCycle(arp.FieldCycleStartDate!.Value.Date, taskStart, planning.RepeatType,
                    arp.FieldCycleShift ?? 0)
                : new FieldCycle(taskStart, taskStart, planning.RepeatType, 0);
        }

        public List<FormField> FrequencyFields { get; }
        public List<DatedRow> Rows { get; }
        public Dictionary<int, CaseInfo> Cases { get; }
        public Dictionary<int, HashSet<int>> Excluded { get; }

        /// <summary>
        /// Candidate round dates up to <paramref name="lastInclusive"/>, ascending: the task's pattern, the original
        /// dates of its rows and the dates of its exceptions (rounds of an older pattern).
        /// </summary>
        public List<(DateTime Date, bool InPattern)> RoundDates(DateTime lastInclusive)
        {
            var pattern = PatternDates(lastInclusive);
            return pattern
                .Concat(Rows.Select(x => x.OriginalDate))
                .Concat(_keptExceptionDates)
                .Where(d => d <= lastInclusive)
                .Distinct()
                .Order()
                .Select(d => (d, pattern.Contains(d)))
                .ToList();
        }

        /// <summary>
        /// Goes through the counted rounds in order and returns, per field, the original dates of the rounds that
        /// have it. <paramref name="decide"/> can give a round other fields than the usual ones: it gets the
        /// round's date, its usual fields and the rounds before it, and returns null to keep the usual ones.
        /// </summary>
        public Dictionary<int, List<DateTime>> FieldsOfCountedRounds(List<(DateTime Date, bool InPattern)> dates,
            Func<DateTime, HashSet<int>, Dictionary<int, List<DateTime>>, HashSet<int>?>? decide = null)
        {
            var earlier = FrequencyFields.ToDictionary(f => f.Id, _ => new List<DateTime>());
            foreach (var (date, inPattern) in dates)
            {
                if (_deleted.Contains(date)) continue;
                var row = PickBest(_rowsByDate[date].Select(x => x.Row), Cases);
                HashSet<int> fields;
                if (row != null)
                {
                    if (Rank(row, Cases) == RowRank.Withdrawn) continue;
                    fields = Cases.TryGetValue(row.MicrotingSdkCaseId, out var sdkCase)
                        ? FieldsOfCase(row.MicrotingSdkCaseId, sdkCase)
                        : DueFields(date, earlier);
                }
                else
                {
                    if (!WillBeCreated(date, inPattern)) continue;
                    fields = DueFields(date, earlier);
                }

                fields = decide?.Invoke(date, fields, earlier) ?? fields;
                foreach (var id in fields) earlier[id].Add(date);
            }

            return earlier;
        }

        /// <summary>
        /// Whether a field of the form is in the round by the due rule: it and every group above it are due. A
        /// field without a frequency is due.
        /// </summary>
        public bool InRound(int fieldId, DateTime date, Dictionary<int, List<DateTime>> earlier)
        {
            for (int? id = fieldId; id is int current; id = _parents.GetValueOrDefault(current))
            {
                if (_frequencyFieldsById.TryGetValue(current, out var field) && !IsDue(field, date, earlier))
                    return false;
            }

            return true;
        }

        /// <summary>The fields with a frequency that the due rule puts in the round.</summary>
        public HashSet<int> DueFields(DateTime date, Dictionary<int, List<DateTime>> earlier) =>
            FrequencyFields.Where(f => InRound(f.Id, date, earlier)).Select(f => f.Id).ToHashSet();

        private bool IsDue(FormField field, DateTime date, Dictionary<int, List<DateTime>> earlier)
        {
            var frequency = field.InForceOn(date);
            return FieldCycleCalculator.IsDue(_cycle, frequency.Unit, frequency.Every, date, earlier[field.Id]);
        }

        /// <summary>
        /// The fields its case has: not left out, and not added to the form after the case was made. A field added
        /// later would otherwise look as if earlier rounds had it. The times are stored to the second, so a field
        /// saved in the same second as the case counts as already there.
        /// </summary>
        private HashSet<int> FieldsOfCase(int caseId, CaseInfo sdkCase)
        {
            var leftOut = Excluded.GetValueOrDefault(caseId);
            return FrequencyFields
                .Where(f => leftOut?.Contains(f.Id) != true
                            && (f.CreatedAt == null || sdkCase.CreatedAt == null || f.CreatedAt <= sdkCase.CreatedAt))
                .Select(f => f.Id).ToHashSet();
        }

        /// <summary>
        /// A round of the pattern without a row: the calendar creates it from today, the catch-up creates the past
        /// ones from 2026-09-17 on, except on a day it leaves alone. A date outside the pattern is never created.
        /// </summary>
        private bool WillBeCreated(DateTime date, bool inPattern) =>
            inPattern
            && (date >= _today
                || (date >= PastOccurrenceCatchUpService.SkipCloudDeployGapStart.Date && !_daysWithRow.Contains(date)));

        private HashSet<DateTime> PatternDates(DateTime lastInclusive)
        {
            // The items-planning enum has no member for 0; it means a task that does not repeat.
            if (_planning.RepeatType == default) return [_planning.StartDate.Date];
            var dates = Calendar.EnumerateOccurrences(_planning, _planning.StartDate.Date, lastInclusive.AddDays(1),
                _arp.RepeatWeekdaysCsv, _arp.RepeatOrdinalWeek, _arp.DayOfWeek).ToList();
            Calendar.ApplyRepeatEndBound(_planning, _arp, dates, lastInclusive);
            return dates.Select(d => d.Date).ToHashSet();
        }
    }
}
