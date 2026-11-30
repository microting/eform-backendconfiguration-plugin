#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.GrpcServices;

namespace BackendConfiguration.Pn.Services.TaskReminders;

/// <summary>Wire names of the app-icon badge shared with clients (docs/task-reminders-contract.md).</summary>
public static class TaskBadgeContract
{
    /// <summary>
    /// Listed by <c>GetServerInfo</c>: the server accepts <c>RegisterPushTokenRequest.app_badge</c>,
    /// counts each opted-in worker's open tasks, and task reminders to an opted-in install carry
    /// that count as the app-icon badge.
    /// </summary>
    public const string Capability = "task_badge";
}

/// <summary>
/// The app-icon badge count of one worker on one property, from the same two lists the app shows
/// (its <c>TaskListModel</c>): open rows of the task tracker that are expired (overdue), plus open
/// rows of the worker's list of today (<see cref="EventsGrpcService.IsOnWorkerList"/>), each
/// (id, date) once. Upcoming days are not counted.
/// </summary>
public static class TaskBadgeCount
{
    /// <param name="trackerRows">The worker's <c>GetTaskTrackerList</c> rows of the property.</param>
    /// <param name="dayRows">The worker's <c>GetTasksForWeek(WorkerTaskListRequest(today))</c> rows.</param>
    /// <param name="todayKey">Today as yyyy-MM-dd.</param>
    public static int Count(IEnumerable<CalendarTaskResponseModel> trackerRows,
        IEnumerable<CalendarTaskResponseModel> dayRows, string todayKey)
    {
        var overdue = trackerRows.Where(t => t.TaskIsExpired && !t.Completed);
        var today = dayRows.Where(t => EventsGrpcService.IsOnWorkerList(t) && t.TaskDate == todayKey && !t.Completed);
        return overdue.Concat(today).Select(t => (t.Id, t.TaskDate)).Distinct().Count();
    }
}
