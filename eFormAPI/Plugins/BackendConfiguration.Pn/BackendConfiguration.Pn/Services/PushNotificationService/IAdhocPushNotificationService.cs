#nullable enable
namespace BackendConfiguration.Pn.Services.PushNotificationService;

using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>Silent (data-only) pushes to flutter-adhoc devices through FirebaseApp "microting-adhoc".</summary>
public interface IAdhocPushNotificationService
{
    /// <summary>
    /// Sends a data-only wake-up to every live adhoc token of the site. Never
    /// throws: every fault is logged, and an unconfigured sender sends nothing.
    /// </summary>
    Task SendSilentToSiteAsync(int sdkSiteId, IReadOnlyDictionary<string, string> data);
}
