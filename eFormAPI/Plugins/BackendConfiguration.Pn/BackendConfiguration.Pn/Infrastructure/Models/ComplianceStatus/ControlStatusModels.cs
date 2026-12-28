#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;

/// <summary>The counts of one row of the Status tab. Percent is null while nothing has fallen due.</summary>
public sealed class ControlStatusNumbers
{
    public int Done { get; init; }
    public int Due { get; init; }
    public int? Percent { get; init; }
    public int NotDone { get; init; }

    /// <summary>The done rounds of <see cref="Done"/> the office registered ("Udført fra kontoret").</summary>
    public int OfficeDone { get; init; }
    public int OpenFollowUps { get; init; }
    public int ControlPoints { get; init; }
}

public class ControlStatusSetRowModel
{
    public int SetId { get; init; }
    public string Name { get; init; } = "";
    public bool IsLocked { get; init; }
    public int PropertyCount { get; init; }
    public ControlStatusNumbers Numbers { get; init; } = new();
}

public sealed class ControlStatusSetModel : ControlStatusSetRowModel
{
    public List<ControlStatusPropertyModel> Properties { get; init; } = [];
}

public sealed class ControlStatusPropertyModel
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string? Chr { get; init; }
    public ControlStatusNumbers Numbers { get; init; } = new();
    public List<ControlStatusGroupModel> Groups { get; init; } = [];
}

public sealed class ControlStatusGroupModel
{
    /// <summary>0 = the control has no folder ("Uden kontrolområde").</summary>
    public int FolderId { get; init; }
    public string Name { get; init; } = "";
    public ControlStatusNumbers Numbers { get; init; } = new();

    /// <summary>Controls on the whole property (LocationKey 0), directly under the group.</summary>
    public List<ControlStatusControlModel> Controls { get; init; } = [];
    public List<ControlStatusAreaModel> Areas { get; init; } = [];
}

public sealed class ControlStatusAreaModel
{
    public int? PropertyLocationId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>The set expects this kind of area but the property has none ("grey dashed").</summary>
    public bool Missing { get; init; }
    public ControlStatusNumbers Numbers { get; init; } = new();
    public List<ControlStatusControlModel> Controls { get; init; } = [];
}

public sealed class ControlStatusControlModel
{
    public int LinkId { get; init; }
    public string Name { get; init; } = "";
    public string StateText { get; init; } = "";
    public ControlStatusNumbers Numbers { get; init; } = new();
}

/// <summary>One round (a Compliance row with its SDK case) as the aggregator counts it.</summary>
public sealed record ControlRound(
    int ComplianceId,
    int PlanningId,
    int PropertyId,
    int MicrotingSdkCaseId,
    DateTime Deadline,
    bool Done,
    DateTime? DoneDate,
    int? WorkerSiteId,
    bool ComplianceRemoved);
