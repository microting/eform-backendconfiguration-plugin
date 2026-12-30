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
    public int FunctionsOn => Functions.Count;
    public int FunctionsTotal => WorkerListFunctions.All.Length;

    /// <summary>The <see cref="WorkerListFunctions"/> the worker has access to, in their order: the icons that are on.</summary>
    public List<string> Functions { get; set; } = [];

    /// <summary>
    /// "n af 6 · standard": the Rolle-rettigheder switch is on, the role has a standard and the worker has no own
    /// choice (as Medarbejdere › Opsætning). False otherwise.
    /// </summary>
    public bool FollowsRoleStandard { get; set; }

    /// <summary>
    /// The worker's login avatar (profile picture or Gravatar, as time planning), or null when the worker's e-mail is
    /// no login; the client then shows the default Gravatar.
    /// </summary>
    public string? AvatarUrl { get; set; }
    public string LanguageCode { get; set; } = "da";
    public DateOnly? HireDate { get; set; }

    /// <summary>No "Ansættelsesdato" yet (a worker made before the view): Redigér shows a warning.</summary>
    public bool HireDateMissing { get; set; }
    public int? ReferencePeriodMonths { get; set; }
    public DateOnly? ResignedAt { get; set; }
    public short? ResignReason { get; set; }
    public string? ResignReasonText { get; set; }
}

/// <summary>The six functions of the list's "Funktioner" column, in Skallen's order (as "Medarbejdere › Opsætning").</summary>
public static class WorkerListFunctions
{
    public const string Compliance = "compliance";
    public const string Adhoc = WorkerFunctionNames.Adhoc;
    public const string Archive = WorkerFunctionNames.Archive;
    public const string Halebid = "halebid";
    public const string Chemical = WorkerFunctionNames.Chemical;
    public const string TimeRegistration = "timeRegistration";

    /// <summary>Same order as ComplianceWorkersService.FunctionsOf.</summary>
    public static readonly string[] All = [Compliance, Adhoc, Archive, Halebid, Chemical, TimeRegistration];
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

    /// <summary>R10: who takes over each gap this save leaves ("Vælg, hvem der overtager").</summary>
    public List<WorkerTakeoverModel>? Takeovers { get; set; }

    /// <summary>R10: "Gem uden at tildele": a Miljøteam gap without a takeover is allowed.</summary>
    public bool SkipMiljoeteam { get; set; }
}

/// <summary>The saved worker, and the notes the dialog shows after a save (not refusals).</summary>
public sealed class WorkerSaveResultModel
{
    public int SiteId { get; set; }
    public string? Initials { get; set; }
    public List<string> Warnings { get; set; } = [];

    /// <summary>R10: set only on the coverage refusal (success false, no message): the gaps to take over.</summary>
    public WorkerCoverageModel? Coverage { get; set; }
}

/// <summary>Ophør.</summary>
public sealed class WorkerResignModel
{
    public DateOnly? ResignedAt { get; set; }

    /// <summary>A <see cref="Services.ComplianceWorkers.WorkerResignReason"/> value, or none ("Årsag (valgfri)").</summary>
    public short? Reason { get; set; }

    /// <summary>Only with Andet (5); at most 250 characters.</summary>
    public string? ReasonText { get; set; }

    /// <summary>R10: who takes over each gap the resignation leaves.</summary>
    public List<WorkerTakeoverModel>? Takeovers { get; set; }

    /// <summary>R10: "Ophør uden at tildele": a Miljøteam gap without a takeover is allowed.</summary>
    public bool SkipMiljoeteam { get; set; }
}

/// <summary>R10: the answer of Ophør; <see cref="Coverage"/> is set only on the coverage refusal.</summary>
public sealed class WorkerResignResultModel
{
    public WorkerCoverageModel? Coverage { get; set; }
}

/// <summary>R10: one gap taken over: the successor joins the group (and gets the property access when missing).</summary>
public sealed class WorkerTakeoverModel
{
    public int PropertyId { get; set; }
    public int TagId { get; set; }
    public int SuccessorSiteId { get; set; }
}

/// <summary>R10: POST workers/coverage-check, the pre-check of one change.</summary>
public sealed class WorkerCoverageCheckModel
{
    public int SiteId { get; set; }
    public List<int>? RemovedTagIds { get; set; }
    public List<int>? RemovedPropertyIds { get; set; }
    public bool Resign { get; set; }
}

/// <summary>R10: the gaps a change leaves, and the active workers who can take them over.</summary>
public sealed class WorkerCoverageModel
{
    public List<WorkerCoverageGapModel> Gaps { get; set; } = [];
    public List<WorkerCoverageCandidateModel> Candidates { get; set; } = [];
}

public sealed class WorkerCoverageGapModel
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = "";
    public int TagId { get; set; }
    public string TagName { get; set; } = "";

    /// <summary>"required" (the group has tasks on the property) or "miljoeteam" (may be left without a successor).</summary>
    public string Kind { get; set; } = WorkerCoverageGapKinds.Required;

    /// <summary>Open Compliance controls, old-calendar group tasks and open Adhoc group tasks on the property.</summary>
    public int OpenCount { get; set; }

    /// <summary>Rollouts whose group on the property is this one (a rerun needs a member there).</summary>
    public int Rollouts { get; set; }
}

public static class WorkerCoverageGapKinds
{
    public const string Required = "required";
    public const string Miljoeteam = "miljoeteam";
}

public sealed class WorkerCoverageCandidateModel
{
    public int SiteId { get; set; }
    public string Name { get; set; } = "";
    public string? RoleName { get; set; }
    public List<int> PropertyIds { get; set; } = [];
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
    /// <summary>"Sprog": the SDK language code ("uk-UA"); only workers with that language.</summary>
    public string? LanguageCode { get; set; }
}

/// <summary>"Vælg fil" (N7): the stored photo's file name.</summary>
public sealed class WorkerPhotoModel
{
    public string? PhotoKey { get; set; }
}

/// <summary>R13: the modes of the bulk "Tildel" calls.</summary>
public static class WorkerBulkModes
{
    /// <summary>"Tilføj": the chosen ones on top of what the workers have.</summary>
    public const string Add = "add";

    /// <summary>"Erstat": only the chosen ones.</summary>
    public const string Replace = "replace";

    /// <summary>"Fjern" (groups only): the chosen ones taken off.</summary>
    public const string Remove = "remove";
}

/// <summary>R13: POST workers/bulk/properties ("Tildel ejendom"), mode add or replace.</summary>
public sealed class WorkerBulkPropertiesModel
{
    public List<int>? SiteIds { get; set; }
    public List<int>? PropertyIds { get; set; }
    public string? Mode { get; set; }

    /// <summary>R10: who takes over each gap the change leaves; sent only after the coverage refusal.</summary>
    public List<WorkerTakeoverModel>? Takeovers { get; set; }

    public bool SkipMiljoeteam { get; set; }
}

/// <summary>R13: POST workers/bulk/groups ("Tildel gruppe"), mode add, replace or remove.</summary>
public sealed class WorkerBulkGroupsModel
{
    public List<int>? SiteIds { get; set; }
    public List<int>? TagIds { get; set; }
    public string? Mode { get; set; }

    /// <summary>R10: who takes over each gap the change leaves; sent only after the coverage refusal.</summary>
    public List<WorkerTakeoverModel>? Takeovers { get; set; }

    public bool SkipMiljoeteam { get; set; }
}

/// <summary>R13: POST workers/bulk/language ("Tildel sprog").</summary>
public sealed class WorkerBulkLanguageModel
{
    public List<int>? SiteIds { get; set; }
    public string? LanguageCode { get; set; }
}

/// <summary>R13: the answer of a bulk call: one result per worker, or (refused, nothing written) the coverage.</summary>
public sealed class WorkerBulkResultModel
{
    public List<WorkerBulkWorkerResultModel> Results { get; set; } = [];

    /// <summary>R10: set only on the coverage refusal (success false, no message).</summary>
    public WorkerCoverageModel? Coverage { get; set; }
}

public sealed class WorkerBulkWorkerResultModel
{
    public int SiteId { get; set; }
    public string Name { get; set; } = "";
    public bool Success { get; set; }

    /// <summary>The localised refusal, or a note (R9's "ikke i en gruppe") on success.</summary>
    public string? Message { get; set; }
}
