#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>The locked control sets this release ships.</summary>
public interface ILockedSetSource
{
    IReadOnlyList<LockedSetDefinition> Load();
}
