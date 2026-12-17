#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>Publishes Microting's locked sets in the request that turns the compliance module on, after the locked templates (order 20).</summary>
internal sealed class LockedSetActivationStep(LockedSetPublisher publisher) : IComplianceModuleActivationStep
{
    public int Order => 30;

    public Task RunAsync(CancellationToken ct) => publisher.PublishAsync(ct);
}
