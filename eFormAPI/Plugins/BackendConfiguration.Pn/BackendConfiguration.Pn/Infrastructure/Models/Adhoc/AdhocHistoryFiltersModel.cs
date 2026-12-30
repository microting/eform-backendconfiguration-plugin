// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;

/// <summary>
/// Filters for <c>POST history/index</c> (#1095) - the period chips are
/// resolved client-side to <see cref="DateFrom"/>/<see cref="DateTo"/>
/// (date-only values, compared date-truncated and inclusive of both ends
/// against each row's CompletedAt), plus property/area and tags
/// (<see cref="TagIds"/> is AND-only per the mockup's «Tags i historik (OG)»
/// - unlike <see cref="AdhocTaskFiltersModel"/>'s toggleable AND/OR).
/// </summary>
public class AdhocHistoryFiltersModel
{
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }

    public int? PropertyId { get; set; }
    public int? AreaId { get; set; }

    /// <summary>AND-only: a matching row's task must have ALL of these tags.</summary>
    public List<int> TagIds { get; set; } = [];

    public int PageNumber { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}
