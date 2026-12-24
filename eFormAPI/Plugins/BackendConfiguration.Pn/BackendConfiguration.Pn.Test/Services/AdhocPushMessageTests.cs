using System.Collections.Generic;
using BackendConfiguration.Pn.Services.PushNotificationService;
using FirebaseAdmin.Messaging;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Message shape of the adhoc live-sync wake-up. Nothing on a phone shows when
/// it is wrong: a stray Notification block shows a banner nobody asked for, a
/// missing content-available or background push type is never delivered to a
/// backgrounded iOS app, and an Android push without high priority waits for
/// Doze. Pure, so it lives in the unit suite.
/// </summary>
[TestFixture]
public class AdhocPushMessageTests
{
    private static readonly Dictionary<string, string> Data = new()
    {
        ["type"] = "adhoc_changed",
        ["task_ids"] = "3,7",
        ["property_id"] = "12"
    };

    [Test]
    public void Silent_message_has_no_notification_and_carries_the_data()
    {
        var message = AdhocPushNotificationService.BuildSilentMessage("tok", Data);

        Assert.Multiple(() =>
        {
            Assert.That(message.Notification, Is.Null,
                "a live-sync wake-up must never show anything");
            Assert.That(message.Data, Is.EquivalentTo(Data));
#pragma warning disable CS0618 // Token is the FCM registration token; see BuildMessage.
            Assert.That(message.Token, Is.EqualTo("tok"));
#pragma warning restore CS0618
        });
    }

    [Test]
    public void Android_is_high_priority_and_collapses_on_adhoc_changed()
    {
        var message = AdhocPushNotificationService.BuildSilentMessage("tok", Data);

        Assert.Multiple(() =>
        {
            Assert.That(message.Android, Is.Not.Null);
            Assert.That(message.Android.Priority, Is.EqualTo(Priority.High));
            Assert.That(message.Android.CollapseKey, Is.EqualTo("adhoc_changed"));
            Assert.That(message.Android.Notification, Is.Null);
        });
    }

    [Test]
    public void Apns_is_a_background_push()
    {
        var message = AdhocPushNotificationService.BuildSilentMessage("tok", Data);

        Assert.Multiple(() =>
        {
            Assert.That(message.Apns, Is.Not.Null);
            Assert.That(message.Apns.Aps.ContentAvailable, Is.True);
            Assert.That(message.Apns.Aps.Alert, Is.Null);
            Assert.That(message.Apns.Headers["apns-push-type"], Is.EqualTo("background"));
            Assert.That(message.Apns.Headers["apns-priority"], Is.EqualTo("5"));
        });
    }
}
