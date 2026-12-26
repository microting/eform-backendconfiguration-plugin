#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkerGroups;

using System.Collections.Generic;

/// <summary>"Compliance (ny)" › "Grupper" (R11): the groups, Miljøteam first.</summary>
public sealed class WorkerGroupListModel
{
    public List<WorkerGroupRow> Groups { get; set; } = [];
}

public sealed class WorkerGroupRow
{
    public int TagId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>The Ansvarsområde.</summary>
    public string? Description { get; set; }

    /// <summary>"normal" or "miljoeteam".</summary>
    public string Kind { get; set; } = WorkerGroupKinds.Normal;

    /// <summary>Miljøteam: the plugin refuses its rename, delete and member edits on this page.</summary>
    public bool Locked { get; set; }
    public List<WorkerGroupMember> Members { get; set; } = [];

    /// <summary>"Åbne opgaver i Kontroller – hvem kan løse dem": each property with open controls for the group.</summary>
    public List<WorkerGroupOpenTasks> OpenTasks { get; set; } = [];
}

public static class WorkerGroupKinds
{
    public const string Normal = "normal";
    public const string Miljoeteam = "miljoeteam";
}

public sealed class WorkerGroupMember
{
    public int SiteId { get; set; }
    public string Name { get; set; } = "";
    public string? Initials { get; set; }
    public string? RoleName { get; set; }
}

public sealed class WorkerGroupOpenTasks
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = "";
    public int Count { get; set; }

    /// <summary>The group's live members with access to the property.</summary>
    public List<WorkerGroupMember> Members { get; set; } = [];
}

/// <summary>Ny gruppe and Redigér.</summary>
public sealed class WorkerGroupSaveModel
{
    public string? Name { get; set; }
    public string? Description { get; set; }
}

public sealed class WorkerGroupCreatedModel
{
    public int TagId { get; set; }
}

public sealed class StandardGroupsPreviewModel
{
    public List<StandardGroupPreviewRow> Names { get; set; } = [];
    public bool MiljoeteamMissing { get; set; }
}

public sealed class StandardGroupPreviewRow
{
    public string Name { get; set; } = "";
    public bool Exists { get; set; }
}

public sealed class StandardGroupsCreateModel
{
    public List<string>? Names { get; set; }
}

public sealed class StandardGroupsResultModel
{
    public List<string> Created { get; set; } = [];
    public List<string> Skipped { get; set; } = [];
}

public static class MiljoeteamStates
{
    public const string Missing = "missing";
    public const string Ok = "ok";
    public const string DeletedOutside = "deletedOutside";
}

/// <summary>The answer of ensure: Miljøteam's state and, when it is ok, the properties without a member.</summary>
public sealed class MiljoeteamStatusModel
{
    public string State { get; set; } = MiljoeteamStates.Missing;
    public int? TagId { get; set; }
    public string? Name { get; set; }

    /// <summary>Every live property.</summary>
    public int PropertyCount { get; set; }

    /// <summary>Live properties no active Miljøteam member has access to; empty unless the state is ok.</summary>
    public List<MiljoeteamPropertyModel> Without { get; set; } = [];
}

public sealed class MiljoeteamPropertyModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? City { get; set; }
}

public sealed class MiljoeteamEnsureModel
{
    /// <summary>"Opret Miljøteam igen": only after Miljøteam was deleted outside the plugin.</summary>
    public bool Repair { get; set; }
}

public sealed class MiljoeteamAssignModel
{
    public int PropertyId { get; set; }
    public List<int>? SiteIds { get; set; }
}

public sealed class MiljoeteamAssignResultModel
{
    public List<string> Names { get; set; } = [];
}
