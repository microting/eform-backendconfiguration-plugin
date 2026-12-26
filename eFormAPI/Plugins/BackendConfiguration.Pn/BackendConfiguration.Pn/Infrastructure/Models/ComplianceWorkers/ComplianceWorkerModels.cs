#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;

using System;
using System.Collections.Generic;

/// <summary>"Compliance (ny)" › "Medarbejdere": one tab of the list, with both tab counts.</summary>
public sealed class WorkerListModel
{
    public List<WorkerListRow> Rows { get; set; } = [];
    public int ActiveCount { get; set; }
    public int ResignedCount { get; set; }
}

public sealed class WorkerListRow
{
    public int SiteId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Initials { get; set; }

    /// <summary>The photo's file name (N7), or null; the client's cache key for GET workers/{siteId}/photo.</summary>
    public string? PhotoKey { get; set; }
    public string EmployeeNo { get; set; } = "";
    public int? RoleId { get; set; }
    public string? RoleName { get; set; }
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public bool TimeRegistrationEnabled { get; set; }
    public List<WorkerRefModel> Tags { get; set; } = [];
    public List<WorkerPropertyRefModel> Properties { get; set; } = [];

    /// <summary>"Funktioner n af 6": the apps the worker has access to.</summary>
    public int FunctionsOn { get; set; }
    public int FunctionsTotal { get; set; }
    public string LanguageCode { get; set; } = "da";
    public DateOnly? HireDate { get; set; }

    /// <summary>No "Ansættelsesdato" yet (a worker made before the view): Redigér shows a warning.</summary>
    public bool HireDateMissing { get; set; }
    public int? ReferencePeriodMonths { get; set; }
    public DateOnly? ResignedAt { get; set; }
    public short? ResignReason { get; set; }
    public string? ResignReasonText { get; set; }
}

public sealed class WorkerRefModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class WorkerPropertyRefModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? City { get; set; }
}

/// <summary>Opret and Redigér.</summary>
public sealed class WorkerSaveModel
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public string? LanguageCode { get; set; }
    public int? RoleId { get; set; }
    public DateOnly? HireDate { get; set; }

    /// <summary>"48-timers referenceperiode": 4 or 12 months, or none.</summary>
    public int? ReferencePeriodMonths { get; set; }
    public List<int>? PropertyIds { get; set; }
    public List<int>? TagIds { get; set; }
}

/// <summary>The saved worker, and the notes the dialog shows after a save (not refusals).</summary>
public sealed class WorkerSaveResultModel
{
    public int SiteId { get; set; }
    public string? Initials { get; set; }
    public List<string> Warnings { get; set; } = [];
}

/// <summary>Ophør.</summary>
public sealed class WorkerResignModel
{
    public DateOnly? ResignedAt { get; set; }

    /// <summary>A <see cref="Services.ComplianceWorkers.WorkerResignReason"/> value, or none ("Årsag (valgfri)").</summary>
    public short? Reason { get; set; }

    /// <summary>Only with Andet (5); at most 250 characters.</summary>
    public string? ReasonText { get; set; }
}

public sealed class WorkerRoleModel
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsLeader { get; set; }
}

/// <summary>GET workers: the tab and its filters.</summary>
public sealed class WorkerListRequest
{
    /// <summary>"active" (default) or "resigned".</summary>
    public string? Tab { get; set; }
    public string? Search { get; set; }
    public int? RoleId { get; set; }
    public int? TagId { get; set; }
    public int? PropertyId { get; set; }
}

/// <summary>"Vælg fil" (N7): the stored photo's file name.</summary>
public sealed class WorkerPhotoModel
{
    public string? PhotoKey { get; set; }
}
