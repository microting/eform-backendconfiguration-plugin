using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.NotificationLog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Controllers;

/// <summary>
/// Notification dashboard: read-only view of the task-reminder outbox, the eForm app installs (phase 1) and the
/// send log (phase 2). Admin
/// only, as a whole class: it shows every worker's reminders and devices across all properties.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[Route("api/backend-configuration-pn/notification-log")]
public class NotificationLogController(INotificationLogService notificationLogService) : Controller
{
    [HttpPost("index")]
    public async Task<OperationDataResult<NotificationLogListModel>> Index(
        [FromBody] NotificationLogRequestModel request)
        => await notificationLogService.Index(request, HttpContext.RequestAborted);

    [HttpPost("summary")]
    public async Task<OperationDataResult<NotificationLogSummaryModel>> Summary(
        [FromBody] NotificationLogRequestModel request)
        => await notificationLogService.Summary(request, HttpContext.RequestAborted);

    /// <summary>Whether the Firebase key is set (never its value) and how many reminders are overdue.</summary>
    [HttpGet("status")]
    public async Task<OperationDataResult<NotificationLogStatusModel>> Status()
        => await notificationLogService.Status(HttpContext.RequestAborted);

    /// <summary>
    /// Per worker: eForm app installs (never the FCM token) and a 14-day strip of their reminders, by day in
    /// <paramref name="timeZone"/> (the browser's IANA zone; Europe/Copenhagen when missing or unknown).
    /// </summary>
    [HttpGet("devices")]
    public async Task<OperationDataResult<NotificationLogDevicesModel>> Devices([FromQuery] string timeZone)
        => await notificationLogService.Devices(timeZone, HttpContext.RequestAborted);

    /// <summary>Workers and properties that occur in the log, for the filters.</summary>
    [HttpGet("filter-options")]
    public async Task<OperationDataResult<NotificationLogFilterOptionsModel>> FilterOptions()
        => await notificationLogService.FilterOptions(HttpContext.RequestAborted);

    /// <summary>Phase 2: one page of logged FCM sends (counters only; the title while its reminder row exists).</summary>
    [HttpPost("send-log/index")]
    public async Task<OperationDataResult<NotificationSendLogListModel>> SendLog(
        [FromBody] NotificationSendLogRequestModel request)
        => await notificationLogService.SendLog(request, HttpContext.RequestAborted);

    /// <summary>Daily counts of silent calendar pushes over the period.</summary>
    [HttpPost("send-log/silent-summary")]
    public async Task<OperationDataResult<NotificationSilentSummaryModel>> SilentSummary(
        [FromBody] NotificationSendLogRequestModel request)
        => await notificationLogService.SilentSummary(request, HttpContext.RequestAborted);

    /// <summary>Workers that occur in the send log, for its filter.</summary>
    [HttpGet("send-log/filter-options")]
    public async Task<OperationDataResult<NotificationLogFilterOptionsModel>> SendLogFilterOptions()
        => await notificationLogService.SendLogFilterOptions(HttpContext.RequestAborted);

    /// <summary>One send's failed and pruned devices; accepted devices are only a count.</summary>
    [HttpGet("send-log/{id:long}")]
    public async Task<OperationDataResult<NotificationSendLogDetailModel>> SendLogDetail(long id)
        => await notificationLogService.SendLogDetail(id, HttpContext.RequestAborted);
}
