using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>The task list's no-op update model of a task, the base of every edit the task list sends the calendar.</summary>
internal interface IControlTaskUpdateModelSource
{
    /// <summary>The task list's BuildUpdateModel; null when the task does not exist or is removed.</summary>
    Task<CalendarTaskUpdateRequestModel?> BuildUpdateModelAsync(int areaRulePlanningId);
}
