#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;

/// <summary>The app SDK sites that can see task <paramref name="TaskId"/> right now; empty for a removed task.</summary>
public sealed record AdhocAudience(int TaskId, int PropertyId, IReadOnlySet<int> SiteIds);
