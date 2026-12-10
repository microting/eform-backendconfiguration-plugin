#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;

/// <summary>POST {id}/dispatch (Udsend, spec §13.1): the full new recipient set, plus an optional deadline and comment.</summary>
public class AdhocDispatchModel
{
    public List<int> SiteIds { get; set; } = [];

    /// <summary>SDK Tags.Id of worker groups.</summary>
    public List<int> GroupIds { get; set; } = [];

    /// <summary>Tenant-local date; null keeps the task's deadline.</summary>
    public DateOnly? DeadlineDate { get; set; }

    /// <summary>Minutes from local midnight; only with <see cref="DeadlineDate"/>.</summary>
    public int? DeadlineTimeMinutes { get; set; }

    /// <summary>
    /// True removes the task's deadline ("Fjern frist" before Udsend). DeadlineDate null alone keeps it, so a clear
    /// needs this flag; it wins over DeadlineDate when both are sent.
    /// </summary>
    public bool ClearDeadline { get; set; }

    /// <summary>Written as a comment by the leader when not blank.</summary>
    public string? Comment { get; set; }

    /// <summary>The EditVersion the leader read (§10.4); see ClaimEditVersionAsync for when 0 is checked.</summary>
    public int ExpectedEditVersion { get; set; }

    public string? ClientRequestId { get; set; }
}

/// <summary>Dispatch's answer: the task and the toast the web shows (J9).</summary>
public class AdhocDispatchResultModel
{
    public AdhocTaskModel Task { get; set; } = null!;
    public AdhocToastModel Toast { get; set; } = null!;
}

/// <summary>
/// An i18n toast (J9): <see cref="Key"/> is AdhocToastDispatched, AdhocToastDispatchedNoDeadline or
/// AdhocToastRedispatched; the web fills {{title}}, {{list}} and {{deadline}} from the other fields.
/// </summary>
public class AdhocToastModel
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>Group names, then worker names, ", "-joined.</summary>
    public string List { get; set; } = "";

    /// <summary>"dd.MM.yyyy" or "dd.MM.yyyy kl. HH.mm" in the tenant zone; "" without a deadline.</summary>
    public string Deadline { get; set; } = "";
}

/// <summary>POST {id}/reassign and gRPC Reassign (spec §13.2): the full new recipient set.</summary>
public class AdhocReassignModel
{
    public List<int> SiteIds { get; set; } = [];
    public List<int> GroupIds { get; set; } = [];
    public string? ClientRequestId { get; set; }
}
