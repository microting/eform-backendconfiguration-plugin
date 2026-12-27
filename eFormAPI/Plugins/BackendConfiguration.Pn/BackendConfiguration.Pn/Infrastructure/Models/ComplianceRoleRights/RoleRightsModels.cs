#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceRoleRights;

using System.Collections.Generic;
using ComplianceWorkers;

/// <summary>The body of PUT compliance-module/role-rights: the Rolle-rettigheder switch (R17a).</summary>
public sealed class RoleRightsSwitchModel
{
    public bool Enabled { get; set; }
}

/// <summary>"Who gains what" if the switch is turned on, and whether it is on now. Nobody loses a right.</summary>
public sealed class RoleRightsPreviewModel
{
    public bool Enabled { get; set; }

    /// <summary>The active workers who gain something, or whose gain R12 would refuse, by name.</summary>
    public List<RoleRightsPreviewWorker> Workers { get; set; } = [];

    /// <summary>
    /// R17b: the workers with a role who keep a right their standard does not give (stored as their own choice).
    /// </summary>
    public int KeepCount { get; set; }
}

public sealed class RoleRightsPreviewWorker
{
    public int SiteId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? RoleName { get; set; }

    /// <summary>The worker's properties (R17-props A: a Leder site counts on the properties the worker is on).</summary>
    public List<string> Properties { get; set; } = [];

    /// <summary>
    /// One entry per gain, by key: <see cref="RoleRightsGains.AppLeader"/>, or a function of the role standard
    /// (<see cref="WorkerFunctionNames"/>, R17b). The page words it.
    /// </summary>
    public List<string> Gains { get; set; } = [];

    /// <summary>R17b: the standard's functions R12 would refuse now; they stay as they are and become own choices.</summary>
    public List<RoleRightsRefusal> Refused { get; set; } = [];
}

/// <summary>A function the standard would change that R12 refuses, with R12's reason as shown.</summary>
public sealed class RoleRightsRefusal
{
    public string Fn { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>What a standards sync wrote, and what it refused (R17b).</summary>
public sealed class RoleStandardsSyncResult
{
    public List<WorkerFunctionChange> Applied { get; set; } = [];
    public List<WorkerFunctionRefusal> Refused { get; set; } = [];
}

/// <summary>What saving a new role on a worker would change (R17b, the Redigér dialog).</summary>
public sealed class RoleChangePreviewModel
{
    public List<WorkerFunctionChange> Changes { get; set; } = [];
    public List<RoleRightsRefusal> Refused { get; set; } = [];
}

/// <summary>The gain keys of the preview besides the role standard's functions (R17b uses the function keys).</summary>
public static class RoleRightsGains
{
    /// <summary>"bliver leder i appen": Adhoc leader rights in the app and the leader notifications (web stays tick-only).</summary>
    public const string AppLeader = "appLeader";
}
