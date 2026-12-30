// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
