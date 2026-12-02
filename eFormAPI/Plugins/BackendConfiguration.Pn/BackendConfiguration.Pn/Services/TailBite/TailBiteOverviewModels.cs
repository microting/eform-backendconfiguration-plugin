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

using System.Collections.Generic;

// The Overblik page's read model (GET properties/{id}/overview). Calendar dates travel as "yyyy-MM-dd" strings (a week is
// named by the Copenhagen date of its Monday); instants are UTC with DateTimeKind.Utc set, so Newtonsoft writes a trailing Z.
// Bitten = minor + severe; only the rows TailBiteCounting counts.

public sealed record TailBiteOverview(IReadOnlyList<OverviewWeek> Weeks, OverviewKpis Kpis, IReadOnlyList<OverviewHeatRow> Heat,
    IReadOnlyList<OverviewWeekCount> Weekly, IReadOnlyList<OverviewOutbreak> OpenOutbreaks);

public sealed record OverviewWeek(string WeekStart);

public sealed record OverviewKpis(OverviewLast7 Last7, OverviewPer100 Per100Last7, OverviewOpenOutbreaks OpenOutbreaks,
    OverviewFollowUpsOverdue FollowUpsOverdue);

/// <summary>The counted pigs of the last 7 days, ending now.</summary>
public sealed record OverviewLast7(int Minor, int Severe);

/// <summary>Bitten pigs of the last 7 days per 100 pigs, over the barns that have a pig count (LocationsWithCount of LocationsTotal).</summary>
public sealed record OverviewPer100(decimal? Value, int LocationsWithCount, int LocationsTotal);

public sealed record OverviewOpenOutbreaks(int Count, int WithoutAssessment);

/// <summary>Open follow-up actions of open outbreaks whose follow-up date is before today in Copenhagen.</summary>
public sealed record OverviewFollowUpsOverdue(int Count, string? OldestFollowUpDate);

/// <summary>A barn (depth 1) or section (depth 2) with its bitten pigs per week of <see cref="TailBiteOverview.Weeks"/>.</summary>
public sealed record OverviewHeatRow(int LocationId, int? ParentId, string Name, int Depth, IReadOnlyList<int> Weekly, int Total, int? Pigs);

public sealed record OverviewWeekCount(string WeekStart, int Minor, int Severe);

/// <summary>An open outbreak as the outbreak list returns it, with the earliest follow-up date of its open actions.</summary>
public sealed record OverviewOutbreak(OutbreakSummary Summary, string? OldestOpenFollowUp);
