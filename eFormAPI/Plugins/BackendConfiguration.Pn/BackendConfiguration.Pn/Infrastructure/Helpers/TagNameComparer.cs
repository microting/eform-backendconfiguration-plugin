// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Globalization;

/// <summary>
/// The one order for a task's tag names everywhere they are listed — task list,
/// calendar, compliance Detaljer/Rapport and their exports, the team list (#1334).
/// Always Danish (a…z, æ, ø, å), case-insensitive, regardless of the user's UI
/// language, so an export is the same whoever downloads it. Needs ICU at runtime
/// (InvariantGlobalization must stay off in the host).
/// </summary>
public static class TagNameComparer
{
    public static readonly StringComparer Danish =
        StringComparer.Create(CultureInfo.GetCultureInfo("da-DK"), ignoreCase: true);
}
