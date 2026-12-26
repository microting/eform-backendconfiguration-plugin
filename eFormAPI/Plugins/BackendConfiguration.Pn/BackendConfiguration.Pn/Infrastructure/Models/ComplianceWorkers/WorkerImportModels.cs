#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;

using System;
using System.Collections.Generic;

/// <summary>"Importér medarbejdere" (N6) › "Tjek rækker": every row of the file with its status. Writes nothing.</summary>
public sealed class WorkerImportPreviewModel
{
    public string FileName { get; set; } = "";
    public List<WorkerImportRowModel> Rows { get; set; } = [];
}

public sealed class WorkerImportRowModel
{
    /// <summary>The spreadsheet's row number (2 is the first worker).</summary>
    public int RowNumber { get; set; }

    /// <summary>"ok" (Klar), "error" (Fejl) or "exists" (Findes allerede).</summary>
    public string Status { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string EmployeeNo { get; set; } = "";
    public DateOnly? HireDate { get; set; }
    public string? RoleName { get; set; }
    public List<string> Groups { get; set; } = [];
    public List<string> Properties { get; set; } = [];
    public string LanguageCode { get; set; } = "da";
    public int? ReferencePeriodMonths { get; set; }
    public List<WorkerImportIssueModel> Issues { get; set; } = [];
}

public sealed class WorkerImportIssueModel
{
    /// <summary>An Opret refusal key (ComplianceWorker…) or an import code (GroupNotFound, …).</summary>
    public string Code { get; set; } = "";

    /// <summary>"error" or "warning".</summary>
    public string Kind { get; set; } = "";

    /// <summary>The localised text.</summary>
    public string Message { get; set; } = "";

    /// <summary>The name the issue is about (the unknown group, role, property, …), when there is one.</summary>
    public string? Value { get; set; }
}

/// <summary>"Importér medarbejdere" › "Færdig": what the commit did with every row.</summary>
public sealed class WorkerImportResultModel
{
    public int ImportedCount { get; set; }
    public List<WorkerImportRowResultModel> Results { get; set; } = [];
}

public sealed class WorkerImportRowResultModel
{
    public int RowNumber { get; set; }
    public string Name { get; set; } = "";

    /// <summary>"imported", "skipped" (not Klar at commit), "failed" or "partial" (the worker exists, without all of it).</summary>
    public string Outcome { get; set; } = "";
    public int? SiteId { get; set; }
    public string? Message { get; set; }
}
