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
/// A missing path (or JSON null) equals a default literal (<c>false</c>, <c>0</c>, <c>""</c>, <c>[]</c>,
/// <c>"…_UNSPECIFIED"</c>): this runner prints default values, Dart's <c>toProto3Json</c> omits them, and both must
/// give the same verdict. Numbers compare by value (2 equals 2.0); a string never equals a number.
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
                             && v.GetValue<string>() is var s
                             && s.StartsWith("${", StringComparison.Ordinal) && s.EndsWith('}') =>
                JsonValue.Create(vars.TryGetValue(s[2..^1], out var value)
                    ? value
                    : throw new KeyNotFoundException($"unknown variable {s}")),
            _ => node?.DeepClone(),
        };

    /// <summary>Every expectation <paramref name="actual"/> breaks; empty = pass.</summary>
    public static IReadOnlyList<string> Mismatches(JsonNode? actual, JsonObject expect) =>
        expect
            .Select(p => (p.Key, Expected: p.Value, Found: Resolve(actual, p.Key)))
            .Where(e => !Matches(e.Found, e.Expected))
            .Select(e => $"{e.Key}: expected {Show(e.Expected)}, got {Show(e.Found)}")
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
        if (expected is not JsonObject { Count: 1 } op || !op.First().Key.StartsWith('$'))
        {
            return LiteralEquals(actual, expected);
        }

        var (name, arg) = op.First();
        return name switch
        {
            "$set" => !IsDefault(actual) == arg!.GetValue<bool>(),
            "$contains" => AnyEquals(actual, arg) == true,
            "$lacks" => AnyEquals(actual, arg) == false,
            "$has" => AnyMatchesAll(actual, arg!.AsObject()) == true,
            "$hasNo" => AnyMatchesAll(actual, arg!.AsObject()) == false,
            "$len" => Items(actual)?.Count == arg!.GetValue<int>(),
            _ => false, // an unknown operator never passes
        };
    }

    /// <summary>Whether some element equals <paramref name="literal"/>; null when the value is not an array.</summary>
    private static bool? AnyEquals(JsonNode? array, JsonNode? literal) =>
        Items(array)?.Any(e => LiteralEquals(e, literal));

    /// <summary>Whether some element matches every sub-path; null when the value is not an array.</summary>
    private static bool? AnyMatchesAll(JsonNode? array, JsonObject subs) =>
        Items(array)?.Any(e => subs.All(s => Matches(Resolve(e, s.Key), s.Value)));

    /// <summary>An array's elements; missing = empty; any other value = null (no match).</summary>
    private static List<JsonNode?>? Items(JsonNode? node) =>
        node switch
        {
            null => [],
            JsonArray arr => arr.ToList(),
            _ => null,
        };

    private static bool LiteralEquals(JsonNode? actual, JsonNode? expected) =>
        actual == null ? IsDefault(expected) : expected != null && DeepEquals(actual, expected);

    private static bool DeepEquals(JsonNode? a, JsonNode? b) =>
        (a, b) switch
        {
            (null, null) => true,
            (JsonArray x, JsonArray y) => x.Count == y.Count && x.Zip(y).All(p => DeepEquals(p.First, p.Second)),
            (JsonObject x, JsonObject y) => x.Count == y.Count
                                            && x.All(p => y.TryGetPropertyValue(p.Key, out var o) && DeepEquals(p.Value, o)),
            (JsonValue x, JsonValue y) when x.GetValueKind() == JsonValueKind.Number
                                            && y.GetValueKind() == JsonValueKind.Number =>
                x.GetValue<decimal>() == y.GetValue<decimal>(),
            (JsonValue x, JsonValue y) => JsonNode.DeepEquals(x, y),
            _ => false,
        };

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
                JsonValueKind.String => v.GetValue<string>() is var s
                                        && (s.Length == 0 || s.EndsWith("_UNSPECIFIED", StringComparison.Ordinal)),
                _ => false,
            },
            _ => false,
        };

    private static string Show(JsonNode? node) => node?.ToJsonString() ?? "<missing>";
}
