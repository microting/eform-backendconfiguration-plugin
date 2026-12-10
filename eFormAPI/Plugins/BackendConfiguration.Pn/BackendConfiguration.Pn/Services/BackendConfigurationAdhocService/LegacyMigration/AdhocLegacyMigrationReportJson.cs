#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>The stored JSON form of <see cref="AdhocLegacyMigrationReport"/>.</summary>
public static class AdhocLegacyMigrationReportJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(AdhocLegacyMigrationReport report) => JsonSerializer.Serialize(report, Options);

    /// <summary>Null for a missing or unparsable value.</summary>
    public static AdhocLegacyMigrationReport? TryDeserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AdhocLegacyMigrationReport>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
