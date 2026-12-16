#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;

/// <summary>Done tasks with a deadline in one ISO week (tenant time), and how many of them were on time.</summary>
public sealed record AdhocKpiWeek(int IsoYear, int IsoWeek, int DoneWithDeadline, int DoneOnTime);

/// <summary>
/// GET adhoc/kpis (spec §16, D1-D4; the WS-U web model): counts only, the web computes the rate and holds the 85 %
/// target. <see cref="OnTimeRate"/> lists every ISO week touching the period, ascending, zeros included.
/// <see cref="ModuleStatus"/> is "requiresAction" | "followUp" | "ok".
/// </summary>
public sealed record AdhocKpisModel(int Open, int UrgentOpen, int OverdueOpen, int DoneInPeriod, int DoneLast7Days,
    IReadOnlyList<AdhocKpiWeek> OnTimeRate, string ModuleStatus);
