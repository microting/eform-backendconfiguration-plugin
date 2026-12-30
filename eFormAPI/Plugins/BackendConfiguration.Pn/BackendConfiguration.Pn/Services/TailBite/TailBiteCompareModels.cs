// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;

/// <summary>
/// One property's row of "Compare properties" over the report's weeks. <see cref="Bitten"/> is minor + severe of the counted
/// rows (TailBiteCounting) registered in the period; <see cref="ShareSevere"/> is severe ÷ bitten (0..1), null without bites.
/// <see cref="Per100PerWeek"/> is the mean over the weeks of the week's bitten pigs per 100 pigs, one decimal; it is null, and
/// <see cref="Per100Missing"/> true, when any week has no pig count or a count of 0. <see cref="Outbreaks"/> counts the outbreaks
/// opened in the period and <see cref="MedianDaysToClose"/> is the median of the closed ones' Copenhagen calendar days from
/// opening to closing (closed the day it opened = 0), null when none of them is closed.
/// </summary>
public sealed record TailBitePropertyComparison(int PropertyId, string Name, int Bitten, int Severe, double? ShareSevere,
    double? Per100PerWeek, bool Per100Missing, int Outbreaks, double? MedianDaysToClose);

/// <summary>
/// "Compare properties": every property where the caller is a tail-bite manager and tail biting is enabled, by name.
/// <see cref="Weeks"/> are the starts of the period's Copenhagen weeks (Monday 00:00, as UTC), oldest first.
/// </summary>
public sealed record TailBiteCompareReport(IReadOnlyList<DateTime> Weeks, IReadOnlyList<TailBitePropertyComparison> Properties);
