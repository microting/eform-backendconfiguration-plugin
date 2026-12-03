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
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

// Read models of the tail-bite Reports tab. Timestamps are UTC with DateTimeKind.Utc set, so Newtonsoft writes a trailing Z.

/// <summary>How many of the period's assessed outbreaks answered yes for one factor.</summary>
public sealed record TailBiteFactorCount(TailBiteFactor Factor, int Yes);

/// <summary>
/// "What triggers outbreaks": the property's outbreaks opened from <see cref="From"/> (Copenhagen midnight, as UTC) up to
/// <see cref="To"/> (now). <see cref="Factors"/> lists all six factors, most yes answers first; an outbreak without a risk
/// assessment is counted in <see cref="NotAssessed"/> only.
/// </summary>
public sealed record TailBiteFactorReport(DateTime From, DateTime To, int Outbreaks, int Assessed, int NotAssessed,
    IReadOnlyList<TailBiteFactorCount> Factors);

/// <summary>
/// One action type of "Which actions work" (owner decision D3). <see cref="Used"/> counts the counted registration rows (one per
/// pen) that carried the action in the period; <see cref="MedianDays"/> is the median of whole days (elapsed time floored) from
/// such a row to the next bitten counted row in the same pen, null when none was bitten again; those never bitten again are
/// counted in <see cref="NoNewBites"/> only. A deleted action type keeps its name, flagged <see cref="Deleted"/>.
/// </summary>
public sealed record TailBiteActionEffect(int ActionTypeId, string Name, bool Deleted, int Used, double? MedianDays, int NoNewBites);

/// <summary>"Which actions work": the actions registered from <see cref="From"/> (Copenhagen midnight, as UTC) up to <see cref="To"/> (now), most used first.</summary>
public sealed record TailBiteActionEffectReport(DateTime From, DateTime To, IReadOnlyList<TailBiteActionEffect> Actions);
