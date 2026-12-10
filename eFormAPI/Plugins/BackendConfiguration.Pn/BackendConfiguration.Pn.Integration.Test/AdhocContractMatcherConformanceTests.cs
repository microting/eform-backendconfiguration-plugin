#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The contract-scene matcher (WS-R) against the shared <c>_matcher-conformance.json</c>, which flutter-adhoc's Dart
/// matcher must pass too. No database.
/// </summary>
[TestFixture]
public class AdhocContractMatcherConformanceTests
{
    public static IEnumerable<TestCaseData> Cases() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractScene.Directory, "_matcher-conformance.json")))!
            .AsArray()
            .Select(c => new TestCaseData(c!["actual"]?.DeepClone(), c["expect"]!.AsObject().DeepClone().AsObject(),
                    c["pass"]!.GetValue<bool>(), c["about"]!.GetValue<string>())
                .SetName($"Conformance: {c["about"]!.GetValue<string>()}"));

    [TestCaseSource(nameof(Cases))]
    public void Conformance(JsonNode? actual, JsonObject expect, bool pass, string about)
    {
        Assert.That(ContractMatcher.Mismatches(actual, expect).Count == 0, Is.EqualTo(pass), about);
    }

    [Test]
    public void Interpolate_ReplacesWholeStringsAtAnyDepth()
    {
        var vars = new Dictionary<string, string> { ["me"] = "17", ["taskId"] = "42" };
        var node = JsonNode.Parse("""{"ids":["${me}"],"task":{"id":"${taskId}","title":"x ${me}"}}""")!;

        var result = ContractMatcher.Interpolate(node, vars);

        Assert.That(result.ToJsonString(), Is.EqualTo("""{"ids":["17"],"task":{"id":"42","title":"x ${me}"}}"""));
    }

    [Test]
    public void Interpolate_UnknownName_Throws()
    {
        var ex = Assert.Throws<KeyNotFoundException>(() =>
            ContractMatcher.Interpolate(JsonNode.Parse("""{"id":"${nope}"}""")!, new Dictionary<string, string>()));
        Assert.That(ex!.Message, Does.Contain("${nope}"));
    }

    [Test]
    public void Load_UnknownStepKey_Throws()
    {
        var ex = Assert.Throws<FormatException>(() =>
            ContractScene.Parse("inline", """{"steps":[{"rpc":"GetTask","expected":{}}]}"""));
        Assert.That(ex!.Message, Does.Contain("expected"));
    }

    [Test]
    public void Load_UnknownGivenKey_Throws()
    {
        Assert.Throws<FormatException>(() =>
            ContractScene.Parse("inline", """{"given":{"submitonly":true},"steps":[]}"""));
    }

    [Test]
    public void Capture_ReadsStringsAndNumbers_MissingThrows()
    {
        var actual = JsonNode.Parse("""{"task":{"id":"9","editVersion":1}}""");

        Assert.That(ContractMatcher.Capture(actual, "task.id"), Is.EqualTo("9"));
        Assert.That(ContractMatcher.Capture(actual, "task.editVersion"), Is.EqualTo("1"));
        Assert.Throws<KeyNotFoundException>(() => ContractMatcher.Capture(actual, "task.nope"));
    }

    [Test]
    public void ClientVersion_NullSendsNone_OmittedInherits()
    {
        var scene = ContractScene.Parse("inline",
            """{"steps":[{"rpc":"A","clientVersion":null},{"rpc":"B"},{"rpc":"C","clientVersion":"1.9.0+1"}]}""");
        var pinned = ContractScene.Parse("inline", """{"clientVersion":"3.0.0+1","steps":[{"rpc":"A"}]}""");

        Assert.That(scene.Steps.Select(scene.ClientVersionFor),
            Is.EqualTo(new string?[] { null, ContractScene.DefaultClientVersion, "1.9.0+1" }));
        Assert.That(pinned.ClientVersionFor(pinned.Steps[0]), Is.EqualTo("3.0.0+1"));
    }
}
