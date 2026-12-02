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
using System.Linq;
using System.Linq.Expressions;
using Microting.eForm.Infrastructure.Constants;

/// <summary>
/// Which registration rows count towards bitten-pig totals, sums and charts: the registration is not cancelled, neither the
/// registration nor the row is removed, and the row is not an imported old one (CountUnknown, owner decision D4: imported
/// rows are shown in lists, marked as imported, but never counted).
/// </summary>
internal static class TailBiteCounting
{
    private const string Removed = Constants.WorkflowStates.Removed;

    // Re-checks the Removed filters of TailBiteOutbreakRows.Of so the rule stands on its own.
    private static readonly Expression<Func<OutbreakRowJoin, bool>> CountedExpression = x =>
        x.Registration.CancelledAt == null && x.Registration.WorkflowState != Removed
        && x.Row.WorkflowState != Removed && !x.Row.CountUnknown;

    private static readonly Func<OutbreakRowJoin, bool> CountedFunc = CountedExpression.Compile();

    /// <summary>Only the rows that count, translated into the EF query.</summary>
    public static IQueryable<OutbreakRowJoin> Counted(this IQueryable<OutbreakRowJoin> rows) => rows.Where(CountedExpression);

    /// <summary>The same rule for a row already loaded.</summary>
    public static bool IsCounted(this OutbreakRowJoin row) => CountedFunc(row);
}
