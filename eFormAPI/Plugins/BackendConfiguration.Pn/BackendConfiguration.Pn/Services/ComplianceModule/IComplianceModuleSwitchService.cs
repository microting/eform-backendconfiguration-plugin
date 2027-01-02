using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceModule;

/// <summary>Reads and sets the per-tenant switch of the compliance module (<see cref="ComplianceModuleSwitch"/>).</summary>
public interface IComplianceModuleSwitchService
{
    Task<OperationDataResult<ComplianceModuleStatusModel>> GetStatusAsync(CancellationToken ct = default);

    /// <summary>
    /// On: the admin-only menu entry (its item and security group in one transaction), then the flag, then every
    /// <see cref="IComplianceModuleActivationStep"/> in order. A failed step is sent to Sentry and reported; the flag
    /// stays on. Off: the menu entry's item and template are deleted, then the flag is written; when the delete
    /// fails the flag stays on.
    /// </summary>
    Task<OperationResult> SetAsync(bool enabled, CancellationToken ct = default);

    /// <summary>Writes <see cref="ComplianceLogbooks.LogbooksSwitch"/> via <see cref="PluginSwitchRow"/>; the module switch is not touched.</summary>
    Task<OperationResult> SetLogbooksAsync(bool enabled, CancellationToken ct = default);
}
