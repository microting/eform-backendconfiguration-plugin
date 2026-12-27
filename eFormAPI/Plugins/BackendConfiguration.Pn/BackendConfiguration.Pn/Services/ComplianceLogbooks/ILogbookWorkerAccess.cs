#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System.Threading;
using System.Threading.Tasks;
using UserPropertyAccess;

/// <summary>
/// The M6 hook (L3): whether a worker may use the logbooks of a property. Every LogbookGrpc RPC asks this and nothing
/// else in the logbook code checks access, so M6's rule for an "unticked" worker goes into this one class.
/// </summary>
public interface ILogbookWorkerAccess
{
    Task<bool> CanUseAsync(int sdkSiteId, int propertyId, CancellationToken ct = default);
}

/// <summary>v1: exactly the ListEvents gate, a live PropertyWorker of the site on the property.</summary>
public sealed class LogbookWorkerAccess(IBackendConfigurationUserPropertyAccess propertyAccess) : ILogbookWorkerAccess
{
    public Task<bool> CanUseAsync(int sdkSiteId, int propertyId, CancellationToken ct = default) =>
        propertyAccess.HasAccessAsync(sdkSiteId, propertyId);
}
