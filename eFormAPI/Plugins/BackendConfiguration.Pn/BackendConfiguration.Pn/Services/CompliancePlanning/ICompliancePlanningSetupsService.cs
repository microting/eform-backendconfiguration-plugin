#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>
/// "Planlægning" as Skallen's list of saved setups (E2): one per live rollout, "Start planlagte" and "Nulstil".
/// Every call checks the switch first (404 while off).
/// </summary>
public interface ICompliancePlanningSetupsService
{
    /// <summary>
    /// The live setups, and a deleted one whose reset left live controls, Miljøtilsyn first, then by name. Writes
    /// nothing.
    /// </summary>
    Task<OperationDataResult<List<PlanningSetupModel>>> ListAsync(CancellationToken ct = default);

    /// <summary>
    /// Starts every not started control of the setups that has a task and a group, each on its task's start date,
    /// through the tab's Start action (a passed date or a group without members is refused per control).
    /// </summary>
    Task<OperationDataResult<PlanningStartPlannedResultModel>> StartPlannedAsync(PlanningStartPlannedModel model,
        CancellationToken ct = default);

    /// <summary>
    /// "Nulstil kørsel" and the delete of a setup (decision E0-reset A): not started controls are deleted, running
    /// and paused ones closed with their history kept, then the setup (rollout, properties, plan) is removed; its runs
    /// are kept. When a control cannot be deleted or closed the setup stays and the answer says why.
    /// </summary>
    Task<OperationResult> ResetAsync(int rolloutId, CancellationToken ct = default);
}
