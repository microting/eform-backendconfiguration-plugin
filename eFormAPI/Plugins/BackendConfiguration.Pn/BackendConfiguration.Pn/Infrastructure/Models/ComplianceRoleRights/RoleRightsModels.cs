#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceRoleRights;

using System.Collections.Generic;

/// <summary>The body of PUT compliance-module/role-rights: the Rolle-rettigheder switch (R17a).</summary>
public sealed class RoleRightsSwitchModel
{
    public bool Enabled { get; set; }
}

/// <summary>"Who gains what" if the switch is turned on, and whether it is on now. Nobody loses a right.</summary>
public sealed class RoleRightsPreviewModel
{
    public bool Enabled { get; set; }

    /// <summary>The active workers who gain something, by name.</summary>
    public List<RoleRightsPreviewWorker> Workers { get; set; } = [];
}

public sealed class RoleRightsPreviewWorker
{
    public int SiteId { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? RoleName { get; set; }

    /// <summary>The worker's properties (R17-props A: a Leder site counts on the properties the worker is on).</summary>
    public List<string> Properties { get; set; } = [];

    /// <summary>One entry per gain, by key (<see cref="RoleRightsGains"/>); the page words it.</summary>
    public List<string> Gains { get; set; } = [];
}

/// <summary>The gain keys of the preview. R17b adds the role standard's functions.</summary>
public static class RoleRightsGains
{
    /// <summary>"bliver leder i appen": Adhoc leader rights in the app and the leader notifications (web stays tick-only).</summary>
    public const string AppLeader = "appLeader";
}
