// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// #1372 — which of several live <c>FieldValues</c> rows for one <c>(CaseId, FieldId)</c>
/// holds the current answer.
///
/// <para>A case can carry duplicate rows for one field: reading a case inserts a
/// missing <c>FieldValue</c> without a lock (eform-sdk-dotnet#4904), so two reads insert
/// two rows in the same second, one of them never edited. The case editor saves into
/// whichever row the SDK returns first — usually the LOWEST Id — so "highest Id" is not
/// "most recently written" and the report kept showing the untouched empty row.</para>
///
/// <para>The current row is the last one written: latest <c>UpdatedAt</c> first (an
/// edit bumps it; the column is second-precision, so rows inserted together tie), then a
/// row that has a value over an empty one, then the highest Id. Picture, audio and
/// movie fields are genuinely multi-valued and must not be collapsed by this rule.</para>
/// </summary>
public static class CurrentFieldValueRule
{
    public static IOrderedEnumerable<T> OrderCurrentFirst<T>(
        this IEnumerable<T> rows,
        Func<T, DateTime?> updatedAt,
        Func<T, string> value,
        Func<T, int> id)
        => rows
            .OrderByDescending(updatedAt)
            .ThenByDescending(r => !string.IsNullOrEmpty(value(r)))
            .ThenByDescending(id);
}
