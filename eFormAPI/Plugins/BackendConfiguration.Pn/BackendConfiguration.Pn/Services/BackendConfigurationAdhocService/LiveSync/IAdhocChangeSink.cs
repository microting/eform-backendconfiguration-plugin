#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Where <see cref="IAdhocChangeSignal"/> delivers its batches (the live hub now; a push sink later). Registered with
/// <c>TryAddEnumerable</c>; every registered sink receives every flush. May throw: the signal catches and logs.
/// </summary>
public interface IAdhocChangeSink
{
    Task PublishAsync(IReadOnlyList<AdhocChangeBatch> batches, CancellationToken ct = default);
}
