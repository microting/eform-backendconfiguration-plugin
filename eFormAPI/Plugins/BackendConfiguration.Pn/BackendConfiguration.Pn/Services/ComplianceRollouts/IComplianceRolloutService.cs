#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// Rollouts of a control set to properties (p3s3). Every call reads the module switch first and refuses with 404
/// while it is off. Refusals are thrown as <see cref="ComplianceTemplates.ComplianceRequestException"/> before
/// anything is written: 400 for invalid input, 404 for a missing rollout, run or property.
/// </summary>
public interface IComplianceRolloutService
{
    Task<OperationDataResult<List<ControlRolloutListItemModel>>> ListAsync(CancellationToken ct = default);

    Task<OperationDataResult<ControlRolloutModel>> GetAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Start date today or later, a group per property, StartHour 0-23.5, Duration above 0. With a plan per task
    /// (<see cref="ControlRolloutModel.Templates"/>, E2): every live task of the set once, each with a start date today
    /// or later and a group (0 allowed: unassigned); the defaults are the first task's.
    /// </summary>
    Task<OperationDataResult<int>> CreateAsync(ControlRolloutModel model, CancellationToken ct = default);

    Task<OperationResult> UpdateAsync(int id, ControlRolloutModel model, CancellationToken ct = default);

    /// <summary>The ids of the properties where the group has no live member (Q5).</summary>
    Task<OperationDataResult<List<int>>> CheckGroupAsync(int workerTagId, List<int> propertyIds,
        CancellationToken ct = default);

    /// <summary>
    /// Step 2 of a run ("Planlæg", E2): the set's live tasks with folder, fields and rhythm and the setups that already
    /// have each on the chosen properties, and the worker groups with a live member on at least one of them. Writes
    /// nothing.
    /// </summary>
    Task<OperationDataResult<ControlRolloutPlanModel>> PlanAsync(ControlRolloutPlanRequestModel model,
        CancellationToken ct = default);

    /// <summary>What a run would do, per property, template and place. Writes nothing.</summary>
    Task<OperationDataResult<List<ControlPreviewRowModel>>> PreviewAsync(int id, CancellationToken ct = default);

    /// <summary>A new run, numbered after the last; the rollout's LastRunId.</summary>
    Task<OperationDataResult<ControlRolloutRunModel>> StartRunAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Runs one property of a run: creates every wanted control that has no link yet. Idempotent. Without a plan per
    /// task, a group with no live member on the property is refused (Success false) and counted Failed; nothing is
    /// created there. With one (E2), such a task's control is made unassigned there (group 0) instead.
    /// </summary>
    Task<OperationDataResult<ControlPropertyRunResultModel>> RunPropertyAsync(int id, int runId, int propertyId,
        CancellationToken ct = default);
}
