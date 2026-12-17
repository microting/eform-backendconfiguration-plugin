#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>The locked templates this release ships.</summary>
public interface ILockedTemplateSource
{
    IReadOnlyList<LockedTemplateDefinition> Load();
}
