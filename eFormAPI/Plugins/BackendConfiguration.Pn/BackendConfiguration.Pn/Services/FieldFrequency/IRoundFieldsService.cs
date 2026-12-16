using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

#nullable enable

/// <summary>
/// Which fields a round of a calendar task has, for tasks whose form has fields with a frequency. All dates are
/// original dates: the date the task's pattern gives a round, not the day a single move shows it on.
/// </summary>
public interface IRoundFieldsService
{
    /// <summary>
    /// True when a field of the form has a frequency, the task has compliance on and the tenant runs with
    /// skipCloudDeploy on. Otherwise every round gets the whole form, as today.
    /// </summary>
    Task<bool> UsesFrequencies(AreaRulePlanning arp, int eformId, CancellationToken ct = default);

    /// <summary>The fields a new case for the round on <paramref name="originalDate"/> leaves out.</summary>
    Task<IReadOnlyCollection<int>> GetExcludedFieldIds(AreaRulePlanning arp, int eformId, DateTime originalDate,
        CancellationToken ct = default);

    /// <summary>Leaves the fields that are not due out of the case. Never throws, except when <paramref name="ct"/> is cancelled: on any other error it logs it and leaves the whole form.</summary>
    Task ApplyToCase(AreaRulePlanning arp, int eformId, int sdkCaseId, DateTime originalDate,
        CancellationToken ct = default);

    /// <summary>
    /// Works the open rounds out again, after an earlier round was deleted or moved. Only open rounds with a
    /// Compliance row (its case) are changed, and they only gain fields.
    /// </summary>
    Task RecalculateOpenRounds(AreaRulePlanning arp, int eformId, CancellationToken ct = default);

    /// <summary>
    /// The pattern's date for the round shown on a day. Returns <paramref name="shownDate"/> when no live, not
    /// deleted move ends on that day, and when the task neither has frequencies nor rows with OriginalDate.
    /// </summary>
    Task<DateTime> ToOriginalDate(AreaRulePlanning arp, int eformId, DateTime shownDate,
        CancellationToken ct = default);

    /// <summary>
    /// The round's row in any state, or null. The only place that knows how rows without OriginalDate are
    /// matched. Several rows with the same original date: live first, then completed, then withdrawn.
    /// The row is tracked by the plugin context, so the caller can change it.
    /// </summary>
    Task<Compliance?> FindRow(AreaRulePlanning arp, int eformId, DateTime originalDate,
        CancellationToken ct = default);

    /// <summary>
    /// <see cref="FindRow"/> for many original dates at once, for the passes that go through a whole series: the
    /// rows, the moves and the cases are read once. Same rule as <see cref="FindRow"/>; a date without a row is
    /// not in the result. The rows are for reading: they need not be tracked.
    /// </summary>
    internal async Task<IReadOnlyDictionary<DateTime, Compliance>> FindRows(AreaRulePlanning arp, int eformId,
        IReadOnlyCollection<DateTime> originalDates, CancellationToken ct = default)
    {
        var rows = new Dictionary<DateTime, Compliance>();
        foreach (var date in originalDates.Select(d => d.Date).Distinct())
        {
            if (await FindRow(arp, eformId, date, ct).ConfigureAwait(false) is { } row) rows[date] = row;
        }

        return rows;
    }
}
