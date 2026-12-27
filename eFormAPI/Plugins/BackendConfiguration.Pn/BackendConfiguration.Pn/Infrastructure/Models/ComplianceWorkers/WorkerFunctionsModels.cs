#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;

using System.Collections.Generic;

/// <summary>"Medarbejdere › Opsætning" (R12): every active worker's functions, and the draft's scope.</summary>
public sealed class WorkerFunctionsModel
{
    /// <summary>Separates the browser drafts of users and tenants (as the area matrix's, N3).</summary>
    public string DraftScope { get; set; } = "";

    /// <summary>The Rolle-rettigheder switch (R17a), shown as the page's toggle.</summary>
    public bool RoleRightsEnabled { get; set; }

    public List<WorkerFunctionsRow> Rows { get; set; } = [];
}

/// <summary>What one worker has now. Adhoc, Arkiv and Kemi can be changed; the others are read only (M5, M6).</summary>
public sealed class WorkerFunctionsRow
{
    public int SiteId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Initials { get; set; }
    public string EmployeeNo { get; set; } = "";
    public int? RoleId { get; set; }
    public string? RoleName { get; set; }

    /// <summary>"Leder (fra rollen)": the switch is on, the role has IsLeader and the site has no tick (R17a).</summary>
    public bool RoleLeader { get; set; }

    public List<int> TagIds { get; set; } = [];
    public bool Compliance { get; set; }
    public bool Adhoc { get; set; }
    public bool Archive { get; set; }
    public bool Halebid { get; set; }
    public bool Chemical { get; set; }
    public bool TimeRegistration { get; set; }

    public WorkerFunctionLocks Locks { get; set; } = new();

    /// <summary>
    /// R17b, only while the switch is on and the worker has a role with a standard: the writable functions the role
    /// gives by default. Null otherwise (nothing extra is shown).
    /// </summary>
    public List<string>? RoleStandard { get; set; }

    /// <summary>
    /// R17b: the writable functions that do not follow the standard (an own choice, or a flag changed elsewhere that
    /// the next sync stores as one). The others show "· standard".
    /// </summary>
    public List<string> OwnChoice { get; set; } = [];
}

/// <summary>Per writable cell: why it cannot be changed now (localised), or null.</summary>
public sealed class WorkerFunctionLocks
{
    public string? Adhoc { get; set; }
    public string? Archive { get; set; }
    public string? Chemical { get; set; }
}

/// <summary>The draft, one entry per changed cell (the browser draft's own shape).</summary>
public sealed class WorkerFunctionsApplyModel
{
    public List<WorkerFunctionChange>? Changes { get; set; }
}

public sealed class WorkerFunctionChange
{
    public int SiteId { get; set; }

    /// <summary>adhoc, archive or chemical.</summary>
    public string Fn { get; set; } = "";

    public bool Value { get; set; }
}

public sealed class WorkerFunctionsApplyResult
{
    /// <summary>Cells written, and cells that already had their value (someone made the same change meanwhile).</summary>
    public int Applied { get; set; }

    public List<WorkerFunctionRefusal> Refused { get; set; } = [];
}

public sealed class WorkerFunctionRefusal
{
    public int SiteId { get; set; }
    public string Fn { get; set; } = "";

    /// <summary>The localization key; tests read it.</summary>
    public string Reason { get; set; } = "";

    /// <summary>As shown.</summary>
    public string Message { get; set; } = "";
}

/// <summary>The writable functions, as the draft and the refusals name them.</summary>
public static class WorkerFunctionNames
{
    public const string Adhoc = "adhoc";
    public const string Archive = "archive";
    public const string Chemical = "chemical";

    public static readonly string[] Writable = [Adhoc, Archive, Chemical];
}
