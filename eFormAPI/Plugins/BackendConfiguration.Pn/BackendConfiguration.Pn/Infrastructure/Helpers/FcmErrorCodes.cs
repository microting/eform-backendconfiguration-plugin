#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Text;
using FirebaseAdmin.Messaging;

/// <summary>
/// The error codes the notification send log stores for an FCM send. Kebab case
/// ("unregistered", "sender-id-mismatch"), the same output as the service
/// container's <c>TaskReminderDeliverer.ErrorCode</c>, so every sender writes one
/// vocabulary into NotificationDispatches and NotificationDispatchDeviceFailures.
/// </summary>
public static class FcmErrorCodes
{
    /// <summary>A send that failed without an FCM verdict (network, timeout, unknown fault).</summary>
    public const string SendError = "send-error";

    public static string ToCode(MessagingErrorCode? code)
    {
        if (code == null)
        {
            return SendError;
        }

        var name = code.Value.ToString();
        var result = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                result.Append('-');
            }

            result.Append(char.ToLowerInvariant(name[i]));
        }

        return result.ToString();
    }

    /// <summary>The code for an exception thrown by one FCM send.</summary>
    public static string ToCode(Exception exception) =>
        exception is FirebaseMessagingException fcm ? ToCode(fcm.MessagingErrorCode) : SendError;
}
