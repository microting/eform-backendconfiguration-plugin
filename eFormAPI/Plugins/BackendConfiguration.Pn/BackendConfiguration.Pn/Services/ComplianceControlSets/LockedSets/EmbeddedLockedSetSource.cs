#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>
/// Reads the embedded files Resources/ComplianceSets/*.json, one set per file, ordered by resource name. Enums are
/// written by name. A list left out of a file is empty. The files are read once per process.
/// </summary>
public sealed class EmbeddedLockedSetSource : ILockedSetSource
{
    internal const string ResourcePrefix = "BackendConfiguration.Pn.Resources.ComplianceSets.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Lazy<IReadOnlyList<LockedSetDefinition>> Definitions = new(Read);

    public IReadOnlyList<LockedSetDefinition> Load() => Definitions.Value;

    private static IReadOnlyList<LockedSetDefinition> Read()
    {
        var assembly = typeof(EmbeddedLockedSetSource).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith(ResourcePrefix, StringComparison.Ordinal) &&
                        x.EndsWith(".json", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                                   ?? throw new InvalidOperationException($"Resource {name} is missing");
                var definition = JsonSerializer.Deserialize<LockedSetDefinition>(stream, JsonOptions)
                                 ?? throw new InvalidOperationException($"Locked set {name} is empty");
                return definition with { Templates = definition.Templates ?? [] };
            })
            .ToList();
    }
}
