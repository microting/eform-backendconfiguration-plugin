#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// One shared app-server contract scene (WS-R): a starting state and unary RPC steps with proto3 JSON requests and
/// expected answers. flutter-adhoc vendors the same files (test/contract/scenes/) and runs them against its fake
/// server, so the format is defined once, in the WS-R plan's "Scene format", and both runners implement exactly it.
/// </summary>
/// <param name="ClientVersionSet">Whether the scene names a client version; a JSON null sends no header.</param>
public sealed record ContractScene(
    string Name,
    string About,
    JsonObject Given,
    string? ClientVersion,
    bool ClientVersionSet,
    IReadOnlyList<ContractStep> Steps)
{
    /// <summary>The version a step sends when neither it nor the scene names one.</summary>
    public const string DefaultClientVersion = "2.0.0+1";

    private static readonly string[] SceneKeys = ["about", "given", "clientVersion", "steps"];
    private static readonly string[] GivenKeys = ["submitOnly", "clientCutoff"];
    private static readonly string[] CutoffKeys = ["minClientVersion", "passed"];
    private static readonly string[] StepKeys = ["rpc", "clientVersion", "request", "capture", "expect", "expectError"];
    private static readonly string[] ErrorKeys = ["code", "message"];

    /// <summary>The folder the scenes are copied to next to the test assembly.</summary>
    public static string Directory => Path.Combine(AppContext.BaseDirectory, "TestData", "AdhocContract");

    /// <summary>Every scene file (names starting with <c>_</c> are not scenes), sorted.</summary>
    public static IEnumerable<string> Files() =>
        System.IO.Directory.GetFiles(Directory, "*.json")
            .Where(f => !Path.GetFileName(f).StartsWith('_'))
            .OrderBy(f => f, StringComparer.Ordinal);

    public static ContractScene Load(string path) =>
        Parse(Path.GetFileName(path), File.ReadAllText(path));

    /// <summary>Parses a scene; an unknown key at any level throws, so a typo never passes silently.</summary>
    public static ContractScene Parse(string name, string json)
    {
        var root = JsonNode.Parse(json) as JsonObject
                   ?? throw new FormatException($"{name}: a scene is a JSON object.");
        RejectUnknown(name, "scene", root, SceneKeys);

        var given = root["given"] as JsonObject ?? new JsonObject();
        RejectUnknown(name, "given", given, GivenKeys);
        if (given["clientCutoff"] is JsonObject cutoff)
        {
            RejectUnknown(name, "given.clientCutoff", cutoff, CutoffKeys);
        }

        var steps = (root["steps"] as JsonArray
                     ?? throw new FormatException($"{name}: \"steps\" must be an array."))
            .Select((node, i) => ParseStep(name, i, node))
            .ToList();

        var (version, versionSet) = ReadVersion(root);
        return new ContractScene(name, root["about"]?.GetValue<string>() ?? "", given, version, versionSet, steps);
    }

    /// <summary>Step key, then scene key, then <see cref="DefaultClientVersion"/>; null = send no header.</summary>
    public string? ClientVersionFor(ContractStep step) =>
        step.ClientVersionSet ? step.ClientVersion
        : ClientVersionSet ? ClientVersion
        : DefaultClientVersion;

    private static ContractStep ParseStep(string name, int index, JsonNode? node)
    {
        var step = node as JsonObject ?? throw new FormatException($"{name}: step {index} is not an object.");
        RejectUnknown(name, $"step {index}", step, StepKeys);
        var rpc = step["rpc"]?.GetValue<string>()
                  ?? throw new FormatException($"{name}: step {index} has no \"rpc\".");

        var expectError = step["expectError"] as JsonObject;
        if (expectError != null)
        {
            RejectUnknown(name, $"step {index} expectError", expectError, ErrorKeys);
        }

        var capture = (step["capture"] as JsonObject ?? new JsonObject())
            .ToDictionary(p => p.Key, p => p.Value!.GetValue<string>());
        var (version, versionSet) = ReadVersion(step);
        return new ContractStep(rpc, step["request"] as JsonObject ?? new JsonObject(), version, versionSet,
            step["expect"] as JsonObject, expectError, capture);
    }

    private static (string? Version, bool Set) ReadVersion(JsonObject obj) =>
        obj.TryGetPropertyValue("clientVersion", out var v) ? (v?.GetValue<string>(), true) : (null, false);

    private static void RejectUnknown(string name, string where, JsonObject obj, string[] allowed)
    {
        var unknown = obj.Select(p => p.Key).Where(k => !allowed.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            throw new FormatException($"{name}: unknown key(s) in {where}: {string.Join(", ", unknown)}.");
        }
    }
}

/// <param name="ClientVersionSet">Whether the step names a client version; a JSON null sends no header.</param>
public sealed record ContractStep(
    string Rpc,
    JsonObject Request,
    string? ClientVersion,
    bool ClientVersionSet,
    JsonObject? Expect,
    JsonObject? ExpectError,
    IReadOnlyDictionary<string, string> Capture);
