using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>The task wizard's create path, for a caller that needs the id of the task it made.</summary>
internal interface ITaskWizardCoreCreator
{
    /// <summary>
    /// The unchanged body of the wizard's CreateTask. AreaRulePlanningId is the id of the AreaRulePlanning it wrote;
    /// 0 whenever Result.Success is false.
    /// </summary>
    Task<(OperationResult Result, int AreaRulePlanningId)> CreateTaskCoreAsync(TaskWizardCreateModel createModel);
}
