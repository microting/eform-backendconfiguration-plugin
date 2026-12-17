using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ComplianceModule;

/// <summary>
/// Work that runs when the compliance module is turned on, after the menu entry and the flag, in ascending
/// <see cref="Order"/>. A step must be idempotent: a failed switch-on leaves the flag on, and the step runs again
/// at the next switch-on (or at startup, when the step also runs there).
/// </summary>
public interface IComplianceModuleActivationStep
{
    int Order { get; }

    Task RunAsync(CancellationToken ct);
}
