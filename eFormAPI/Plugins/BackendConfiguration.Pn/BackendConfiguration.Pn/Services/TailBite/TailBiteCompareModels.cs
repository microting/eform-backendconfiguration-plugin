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
