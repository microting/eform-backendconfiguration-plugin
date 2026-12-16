#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;

using System.Linq;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>The legacy task-management tasks (WorkorderCases) that count next to Adhoc tasks until the tenant is migrated.</summary>
internal static class AdhocLegacyTasks
{
    /// <summary>One row per legacy task: the leading case, not removed.</summary>
    internal static IQueryable<WorkorderCase> Leading(BackendConfigurationPnDbContext db) =>
        db.WorkorderCases.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && x.LeadingCase);
}
