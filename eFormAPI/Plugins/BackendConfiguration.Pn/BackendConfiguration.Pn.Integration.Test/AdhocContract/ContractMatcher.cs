#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Interpolation, matching and capture for the shared contract scenes (WS-R "Scene format"). The Dart twin is
/// flutter-adhoc's test/contract/contract_matcher.dart; <c>_matcher-conformance.json</c> pins both to one meaning.
/// <para>
/// A missing path equals a default literal (<c>false</c>, <c>0</c>, <c>""</c>, <c>[]</c>, <c>"…_UNSPECIFIED"</c>):
/// this runner prints default values, Dart's <c>toProto3Json</c> omits them, and both must give the same verdict.
/// </para>
/// </summary>
public static class ContractMatcher
{
    /// <summary>Replaces every string that is exactly <c>${name}</c>, at any depth; an unknown name throws.</summary>
    public static JsonNode Interpolate(JsonNode node, IReadOnlyDictionary<string, string> vars) =>
        InterpolateNode(node, vars)!;

    private static JsonNode? InterpolateNode(JsonNode? node, IReadOnlyDictionary<string, string> vars) =>
        node switch
        {
            JsonObject obj => new JsonObject(obj.Select(p =>
                KeyValuePair.Create(p.Key, InterpolateNode(p.Value, vars)))),
            JsonArray arr => new JsonArray(arr.Select(n => InterpolateNode(n, vars)).ToArray()),
            JsonValue v when v.GetValueKind() == JsonValueKind.String
                             && v.GetValue<string>() is var s && s.StartsWith("${") && s.EndsWith('}') =>
                JsonValue.Create(vars.TryGetValue(s[2..^1], out var value)
                    ? value
                    : throw new KeyNotFoundException($"unknown variable {s}")),
            _ => node?.DeepClone(),
        };

    /// <summary>Every expectation <paramref name="actual"/> breaks; empty = pass.</summary>
    public static IReadOnlyList<string> Mismatches(JsonNode? actual, JsonObject expect) =>
        expect
            .Where(p => !Matches(Resolve(actual, p.Key), p.Value))
            .Select(p => $"{p.Key}: expected {Show(p.Value)}, got {Show(Resolve(actual, p.Key))}")
            .ToList();

    /// <summary>The value at <paramref name="path"/> as a string (JSON text for non-strings); missing throws.</summary>
    public static string Capture(JsonNode? actual, string path)
    {
        var node = Resolve(actual, path) ?? throw new KeyNotFoundException($"capture path {path} is missing");
        return node is JsonValue v && v.GetValueKind() == JsonValueKind.String
            ? v.GetValue<string>()
            : node.ToJsonString();
    }

    /// <summary>A dot path into nested objects; anything else on the way (or JSON null) is missing.</summary>
    private static JsonNode? Resolve(JsonNode? node, string path)
    {
        foreach (var segment in path.Split('.'))
        {
            node = node is JsonObject obj && obj.TryGetPropertyValue(segment, out var next) ? next : null;
        }

        return node;
    }

    private static bool Matches(JsonNode? actual, JsonNode? expected)
    {
        if (expected is JsonObject op && op.Count == 1 && op.First().Key.StartsWith('$'))
        {
            var (name, arg) = (op.First().Key, op.First().Value);
            return name switch
            {
                "$set" => !IsDefault(actual) == arg!.GetValue<bool>(),
                "$contains" => Items(actual)?.Any(e => LiteralEquals(e, arg)) == true,
                "$lacks" => Items(actual)?.Any(e => LiteralEquals(e, arg)) == false,
                "$has" => Items(actual)?.Any(e => MatchesAll(e, (JsonObject)arg!)) == true,
                "$hasNo" => Items(actual)?.Any(e => MatchesAll(e, (JsonObject)arg!)) == false,
                "$len" => Items(actual)?.Count == arg!.GetValue<int>(),
                _ => false, // an unknown operator never passes
            };
        }

        return LiteralEquals(actual, expected);
    }

    private static bool MatchesAll(JsonNode? element, JsonObject subs) =>
        subs.All(p => Matches(Resolve(element, p.Key), p.Value));

    /// <summary>An array's elements; missing = empty; any other value = null (no match).</summary>
    private static List<JsonNode?>? Items(JsonNode? node) =>
        node switch
        {
            null => [],
            JsonArray arr => arr.ToList(),
            _ => null,
        };

    private static bool LiteralEquals(JsonNode? actual, JsonNode? expected) =>
        actual == null ? IsDefault(expected) : expected != null && JsonNode.DeepEquals(actual, expected);

    /// <summary>Missing, null, false, 0, "", "…_UNSPECIFIED" or [].</summary>
    private static bool IsDefault(JsonNode? node) =>
        node switch
        {
            null => true,
            JsonArray arr => arr.Count == 0,
            JsonValue v => v.GetValueKind() switch
            {
                JsonValueKind.False or JsonValueKind.Null => true,
                JsonValueKind.Number => v.GetValue<decimal>() == 0,
                JsonValueKind.String => v.GetValue<string>() is var s && (s.Length == 0 || s.EndsWith("_UNSPECIFIED")),
                _ => false,
            },
            _ => false,
        };

    private static string Show(JsonNode? node) => node?.ToJsonString() ?? "<missing>";
}
