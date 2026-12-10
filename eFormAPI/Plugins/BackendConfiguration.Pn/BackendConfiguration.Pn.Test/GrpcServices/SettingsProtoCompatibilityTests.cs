/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

using System.Linq;
using Microting.Settings.V1;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// Shipped eForm and Adhoc apps were compiled from TestData/settings.v1.frozen.proto. This fixture
/// fails when the server's compiled Settings contract drops or changes anything in that file.
/// Adding rpcs, messages, fields or enum values passes. Never edit the frozen file (#1603).
/// </summary>
[TestFixture]
public class SettingsProtoCompatibilityTests
{
    /// <summary>
    /// The one allowed label change: SetUserPrefsRequest fields 1-3 went from plain
    /// <c>string</c>/<c>bool</c> to proto3 <c>optional</c> (#1603, WS-T contract). On the wire
    /// both encode the same tag and value, so an old app's request reads the same; the server
    /// accepts the fields and ignores them, so presence carries no meaning either way.
    /// </summary>
    private static readonly string[] AllowedBreaks =
    [
        "message microting.settings.v1.SetUserPrefsRequest field 1 'language': presence implicit -> explicit",
        "message microting.settings.v1.SetUserPrefsRequest field 2 'biometric_enabled': presence implicit -> explicit",
        "message microting.settings.v1.SetUserPrefsRequest field 3 'push_enabled': presence implicit -> explicit",
    ];

    private static readonly ProtoContract Frozen = ProtoContract.Parse(AdhocProtoFixtures.Source("settings.v1.frozen.proto"));

    private static readonly ProtoContract Current = ProtoContract.FromDescriptor(SettingsReflection.Descriptor);

    [Test]
    public void CompiledContract_KeepsEverythingTheShippedAppsWereBuiltFrom()
    {
        var breaks = ProtoContractDiff.FindBreakingChanges(Frozen, Current);

        Assert.That(breaks, Is.EquivalentTo(AllowedBreaks), ProtoContractDiff.Describe(breaks));
    }

    /// <summary>Guards the parser: a frozen file that parsed to nothing would pass trivially.</summary>
    [Test]
    public void FrozenFixture_ParsesToTheWholeV1Contract()
    {
        Assert.That(Frozen.Package, Is.EqualTo("microting.settings.v1"));
        Assert.That(Frozen.Services["Settings"].Select(m => m.Name),
            Is.EqualTo(new[] { "RegisterPushToken", "SetUserPrefs", "ReportInstall" }));
        Assert.That(Frozen.Messages, Has.Count.EqualTo(6));
        Assert.That(Frozen.Messages["microting.settings.v1.SetUserPrefsRequest"].Select(f => f.Number),
            Is.EqualTo(new[] { 1, 2, 3 }));
    }

    [Test]
    public void NewRpcAndPrefsShape_AreCompiled()
    {
        Assert.That(Current.Services["Settings"].Select(m => m.Name), Does.Contain("GetUserPrefs"));
        Assert.That(Current.Enums["microting.settings.v1.NotificationCategory"], Is.EquivalentTo(new System.Collections.Generic.Dictionary<string, int>
        {
            ["NOTIFICATION_CATEGORY_UNSPECIFIED"] = 0,
            ["NOTIFICATION_CATEGORY_TASK_ASSIGNED"] = 1,
            ["NOTIFICATION_CATEGORY_TASK_COMMENTED"] = 2,
            ["NOTIFICATION_CATEGORY_TASK_COMPLETED"] = 3,
            ["NOTIFICATION_CATEGORY_TASK_OVERDUE"] = 4,
        }));
        Assert.That(Current.Messages["microting.settings.v1.AppPrefs"].Single(f => f.Number == 3),
            Is.EqualTo(new ProtoContract.Field("location_on_completion", 3, "bool", false, null, true)),
            "optional: absent in SetUserPrefs keeps the stored value");
        Assert.That(Current.Messages["microting.settings.v1.SetUserPrefsRequest"].Select(f => (f.Name, f.Number)),
            Is.EqualTo(new[] { ("language", 1), ("biometric_enabled", 2), ("push_enabled", 3), ("app_id", 4), ("app_prefs", 5) }));
    }
}
