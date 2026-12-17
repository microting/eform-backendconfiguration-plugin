#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>
/// Reads the embedded files Resources/ComplianceTemplates/*.json, one template per file, ordered by resource name.
/// Enums are written by name. A list left out of a file is empty. The files are read once per process.
/// </summary>
public sealed class EmbeddedLockedTemplateSource : ILockedTemplateSource
{
    internal const string ResourcePrefix = "BackendConfiguration.Pn.Resources.ComplianceTemplates.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Lazy<IReadOnlyList<LockedTemplateDefinition>> Definitions = new(Read);

    public IReadOnlyList<LockedTemplateDefinition> Load() => Definitions.Value;

    private static IReadOnlyList<LockedTemplateDefinition> Read()
    {
        var assembly = typeof(EmbeddedLockedTemplateSource).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith(ResourcePrefix, StringComparison.Ordinal) &&
                        x.EndsWith(".json", StringComparison.Ordinal))
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                                   ?? throw new InvalidOperationException($"Resource {name} is missing");
                return Normalize(Parse(stream, name));
            })
            .ToList();
    }

    internal static LockedTemplateDefinition Parse(Stream stream, string name) =>
        JsonSerializer.Deserialize<LockedTemplateDefinition>(stream, JsonOptions)
        ?? throw new InvalidOperationException($"Locked template {name} is empty");

    private static LockedTemplateDefinition Normalize(LockedTemplateDefinition definition) => definition with
    {
        FolderPath = definition.FolderPath ?? [],
        Fields = (definition.Fields ?? []).Select(field => field with
        {
            Options = field.Options ?? [],
            Rules = field.Rules ?? []
        }).ToList()
    };
}
