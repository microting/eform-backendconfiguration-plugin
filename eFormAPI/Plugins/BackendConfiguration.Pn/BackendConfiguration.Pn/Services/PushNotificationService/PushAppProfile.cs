#nullable enable
namespace BackendConfiguration.Pn.Services.PushNotificationService;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

/// <summary>
/// Which mobile app a <see cref="PushNotificationService"/> pushes to: the
/// AppId of the tokens it selects, the named FirebaseApp it owns and the
/// configuration key holding that Firebase project's service-account JSON.
/// One profile is one Firebase project; a token minted by another app returns
/// SENDER_ID_MISMATCH, so a sender only ever targets its own AppId.
/// </summary>
/// <param name="WarnOnceWhenUnconfigured">
/// Log one warning per process when the credential is missing. Off for eform,
/// where no credential is the normal state of every deployment that has not
/// opted into push.
/// </param>
public sealed record PushAppProfile(
    string AppId,
    string FirebaseAppName,
    string ServiceAccountKey,
    bool WarnOnceWhenUnconfigured)
{
    /// <summary>
    /// flutter-eform. Every value is a wire value (see the remarks at the top
    /// of <see cref="PushNotificationService"/>); PushNotificationServiceTests
    /// pins them as literals.
    /// </summary>
    public static readonly PushAppProfile Eform = new(
        DeviceAppIds.Eform,
        "microting-eform",
        PushNotificationService.ServiceAccountConfigurationKey,
        false);

    /// <summary>flutter-adhoc: the live-sync silent pushes. Same app name as the service's adhoc sender.</summary>
    public static readonly PushAppProfile Adhoc = new(
        DeviceAppIds.Adhoc,
        "microting-adhoc",
        AdhocSettings.FirebaseServiceAccountJsonName,
        true);
}
