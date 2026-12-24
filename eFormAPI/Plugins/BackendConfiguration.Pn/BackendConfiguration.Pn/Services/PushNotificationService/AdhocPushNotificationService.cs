#nullable enable
namespace BackendConfiguration.Pn.Services.PushNotificationService;

using System.Collections.Generic;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using FirebaseAdmin.Messaging;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// The adhoc live-sync sender: <see cref="PushNotificationService"/> keyed to
/// <see cref="PushAppProfile.Adhoc"/>, so token selection, the named
/// FirebaseApp and the prune rule are the eform sender's, applied to the
/// adhoc app's tokens and Firebase project.
/// </summary>
public sealed class AdhocPushNotificationService(
    BackendConfigurationPnDbContext db,
    ILogger<AdhocPushNotificationService> logger,
    NotificationSendLogWriter? sendLog = null)
    : PushNotificationService(db, logger, sendLog, PushAppProfile.Adhoc), IAdhocPushNotificationService
{
    private const string CollapseKey = "adhoc_changed";

    /// <summary>
    /// Not recorded in the notification send log: a silent hint is not a
    /// notification anyone sees, and one per write would drown the log.
    /// </summary>
    public Task SendSilentToSiteAsync(int sdkSiteId, IReadOnlyDictionary<string, string> data) =>
        SendBuiltToSiteAsync(sdkSiteId, token => BuildSilentMessage(token, data), logSubject: null);

    /// <summary>
    /// A data-only wake-up: no Notification block anywhere. APNs needs
    /// content-available plus the background push type and priority 5, or
    /// iOS drops it; Android gets high priority so Doze does not hold it, and
    /// a collapse key so a burst of hints for an offline device folds into one.
    /// </summary>
    internal static Message BuildSilentMessage(string token, IReadOnlyDictionary<string, string> data) =>
        new()
        {
            // CS0618: Token, not Fid - see PushNotificationService.BuildMessage.
#pragma warning disable CS0618
            Token = token,
#pragma warning restore CS0618
            Data = data,
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                CollapseKey = CollapseKey
            },
            Apns = new ApnsConfig
            {
                Aps = new Aps { ContentAvailable = true },
                Headers = new Dictionary<string, string>
                {
                    ["apns-push-type"] = "background",
                    ["apns-priority"] = "5"
                }
            }
        };
}
