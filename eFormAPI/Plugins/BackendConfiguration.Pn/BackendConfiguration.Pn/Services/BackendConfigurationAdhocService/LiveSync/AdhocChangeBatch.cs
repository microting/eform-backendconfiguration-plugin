#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;

/// <summary>
/// One live hint: tasks of <paramref name="PropertyId"/> that changed the same way (<paramref name="Kind"/>, one of
/// <see cref="Hubs.AdhocChangeKinds"/>), and the app sites that see (or just lost) any of them. Ids only.
/// </summary>
public sealed record AdhocChangeBatch(int PropertyId, IReadOnlyList<int> TaskIds, IReadOnlySet<int> SiteIds, string Kind);
