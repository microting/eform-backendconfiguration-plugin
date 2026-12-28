#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>
/// The "Planlægning" tab (p3s6): a property's controls with the state their task has, and the actions start, pause,
/// resume, close, "Anvend", group, start date and "Opret igen". Every call checks the switch first (404 while off);
/// refusals of a whole request are thrown as <see cref="ComplianceTemplates.ComplianceRequestException"/>.
/// </summary>
public interface ICompliancePlanningService
{
    /// <summary>
    /// The property's controls; with <paramref name="rolloutId"/> (a setup opened in Planlægning, E2) only those the
    /// setup made.
    /// </summary>
    Task<OperationDataResult<CompliancePlanningModel>> GetAsync(int propertyId, int? rolloutId = null,
        CancellationToken ct = default);

    /// <summary>
    /// Applies the action to each control in turn, each through today's task-list rail with one id; one control's
    /// refusal or failure is its own result and does not stop the others.
    /// </summary>
    Task<OperationDataResult<List<ControlActionResultModel>>> ApplyAsync(ControlPlanningActionModel model,
        CancellationToken ct = default);
}
