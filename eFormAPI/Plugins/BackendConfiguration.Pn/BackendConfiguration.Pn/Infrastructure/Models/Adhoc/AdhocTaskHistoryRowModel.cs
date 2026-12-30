// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;

/// <summary>
/// One row of the Historik table (mockup parity, #1095) - one row per task
/// currently Completed or Archived, sorted by <see cref="CompletedAt"/>
/// descending. Replaces the old per-event <c>AdhocTaskHistoryEventModel</c>
/// (created/assigned/completed/archived/commented event explosion) - see
/// <see cref="Services.BackendConfigurationAdhocService.IBackendConfigurationAdhocService.ListHistory"/>.
/// </summary>
public class AdhocTaskHistoryRowModel
{
    public int TaskId { get; set; }
    public string TaskTitle { get; set; } = "";

    /// <summary>
    /// The "Løst" date - always populated (a row is Completed by invariant:
    /// Archived ⇒ Completed ⇒ CompletedAt set). Never the archive date.
    /// </summary>
    public DateTime CompletedAt { get; set; }

    /// <summary>
    /// Display name of the recorded performer; empty string when the task
    /// was completed with no recorded performer (a dashboard admin
    /// completing without selecting one stamps a null CompletedByWorkerId).
    /// </summary>
    public string CompletedByName { get; set; } = "";

    /// <summary>Only Completed or Archived occur in Historik - Open never does.</summary>
    public AdhocTaskStatusFilter Status { get; set; }

    public string PropertyName { get; set; } = "";
    public string? AreaName { get; set; }

    public List<string> TagNames { get; set; } = [];

    public string? LastCommentText { get; set; }
    public string? LastCommentAuthor { get; set; }
    public DateTime? LastCommentAt { get; set; }
}
