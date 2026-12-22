#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>
/// "Udfør fra kontoret" (p4s4): an administrator registers a control round from the office on behalf of a worker;
/// each deviation becomes an Adhoc follow-up assigned to that worker. Every call answers 404 while the module is off,
/// and 404 for a round that is not a live control's round.
/// </summary>
public interface IComplianceOfficeRegistrationService
{
    /// <summary>The dialog: the round, its fields as the app shows them, the default worker and the workers.</summary>
    Task<OperationDataResult<OfficeRegistrationFormModel>> GetAsync(int complianceId, CancellationToken ct = default);

    /// <summary>
    /// Registers the round as the chosen worker through the compliance page's own completion, then records the
    /// registrar and the deviations and makes their follow-ups. A round the office registered before answers 200
    /// with <see cref="OfficeRegistrationResultModel.AlreadyRegistered"/> and only finishes follow-ups still missing,
    /// under the round's lock (409 "busy" while another holds it); "Opret opfølgninger igen" posts that repeat. Part 4b:
    /// a done round the app completed whose rule follow-ups are owed answers the same way and finishes only those.
    /// </summary>
    Task<OperationDataResult<OfficeRegistrationResultModel>> RegisterAsync(int complianceId,
        OfficeRegistrationModel model, CancellationToken ct = default);
}
