#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <summary>The Miljøtilsyn version banner (E5): what Microting's latest version added, and its dismissal per customer.</summary>
public interface IMiljoetilsynVersionService
{
    Task<OperationDataResult<MiljoetilsynVersionModel>> GetAsync(CancellationToken ct = default);

    /// <summary>"Ikke relevant for os": hides the banner until Microting publishes a later version.</summary>
    Task<OperationResult> DismissAsync(CancellationToken ct = default);
}
