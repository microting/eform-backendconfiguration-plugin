using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.NotificationLog;

/// <summary>
/// Read-only admin view of push notifications, phase 1: the task-reminder outbox (TaskNotifications). One row per
/// worker (site), no per-device outcome. Writes nothing.
/// </summary>
public interface INotificationLogService
{
    Task<OperationDataResult<NotificationLogListModel>> Index(NotificationLogRequestModel request,
        CancellationToken cancellationToken = default);

    Task<OperationDataResult<NotificationLogSummaryModel>> Summary(NotificationLogRequestModel request,
        CancellationToken cancellationToken = default);

    Task<OperationDataResult<NotificationLogStatusModel>> Status(CancellationToken cancellationToken = default);

    /// <param name="timeZone">The viewer's IANA zone, which defines the strip's days; Europe/Copenhagen when unknown.</param>
    Task<OperationDataResult<NotificationLogDevicesModel>> Devices(string timeZone,
        CancellationToken cancellationToken = default);

    Task<OperationDataResult<NotificationLogFilterOptionsModel>> FilterOptions(
        CancellationToken cancellationToken = default);
}
