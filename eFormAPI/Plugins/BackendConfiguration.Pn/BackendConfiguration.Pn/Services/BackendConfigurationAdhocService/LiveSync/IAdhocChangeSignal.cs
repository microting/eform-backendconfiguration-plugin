#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Threading.Tasks;
using Hubs;

/// <summary>
/// The live-sync hint for adhoc task writes, scoped to the request. Per write: <see cref="BeforeAsync"/> with the ids
/// the write touches (empty for a create), the write, <see cref="Changed"/> with the ids it changed, then
/// <see cref="FlushAsync"/>. With <c>AdhocLiveSyncEnabled</c> off every call is a no-op. Never throws.
/// </summary>
public interface IAdhocChangeSignal
{
    /// <summary>Records who sees <paramref name="taskIds"/> now, so a write that takes the task away still reaches them.</summary>
    Task BeforeAsync(IReadOnlyCollection<int> taskIds);

    /// <summary>Marks <paramref name="taskIds"/> as changed; <see cref="AdhocChangeKinds.Removed"/> wins over Changed.</summary>
    void Changed(IReadOnlyCollection<int> taskIds, string kind = AdhocChangeKinds.Changed);

    /// <summary>
    /// Sends one batch per property and kind to every sink and clears the state; a task moved to another property is
    /// also sent as <see cref="AdhocChangeKinds.Removed"/> for its old property.
    /// </summary>
    Task FlushAsync();
}
