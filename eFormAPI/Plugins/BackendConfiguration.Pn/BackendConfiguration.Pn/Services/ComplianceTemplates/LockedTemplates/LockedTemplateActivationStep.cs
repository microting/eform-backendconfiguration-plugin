#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>Publishes Microting's locked templates in the request that turns the compliance module on.</summary>
public sealed class LockedTemplateActivationStep(LockedTemplatePublisher publisher) : IComplianceModuleActivationStep
{
    public int Order => 20;

    public Task RunAsync(CancellationToken ct) => publisher.PublishAsync(ct);
}
