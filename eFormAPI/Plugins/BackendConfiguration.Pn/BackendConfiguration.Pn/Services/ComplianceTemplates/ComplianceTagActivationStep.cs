#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microting.eFormApi.BasePn.Abstractions;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// Switch-on makes sure the "Compliance (ny)" tag exists and is live, before the locked templates are published
/// (Order 20). Idempotent: a second run finds the tag. Switch-off leaves the tag, as it leaves the template forms.
/// </summary>
internal sealed class ComplianceTagActivationStep(IEFormCoreService coreHelper) : IComplianceModuleActivationStep
{
    public int Order => 10;

    public async Task RunAsync(CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdkDb = core.DbContextHelper.GetDbContext();
        await ComplianceTemplateTag.EnsureAsync(sdkDb, ct).ConfigureAwait(false);
    }
}
