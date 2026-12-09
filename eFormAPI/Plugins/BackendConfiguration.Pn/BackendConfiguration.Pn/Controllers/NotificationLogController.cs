using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.NotificationLog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Controllers;

/// <summary>
/// Notification dashboard, phase 1: read-only view of the task-reminder outbox and the eForm app installs. Admin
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
}
