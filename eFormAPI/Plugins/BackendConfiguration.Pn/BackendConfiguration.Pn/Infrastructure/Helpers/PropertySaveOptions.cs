#nullable enable
using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

/// <summary>
/// What the new Ejendomme page (Compliance (ny), R7) changes in the shared property create and update
/// (<see cref="BackendConfigurationPropertiesServiceHelper"/>). The old page passes none and keeps today's behaviour; a caller that passes options has run
/// <see cref="PropertyValidator"/>, so Create skips its old inline checks.
/// </summary>
public sealed class PropertySaveOptions
{
    /// <summary>The PlanningTag's name; null keeps the old "0. Name - Address".</summary>
    public string? PlanningTagName { get; init; }

    /// <summary>Writes the new columns on the row before it is saved, so they are part of the same save.</summary>
    public Action<Property>? Configure { get; init; }
}
