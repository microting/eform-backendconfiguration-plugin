#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The web user's own e-mail mode for tasks submitted to Til fordeling: "none" | "perEvent" | "dailySummary"
/// (lower camel case, as <c>me.role</c>). Default "dailySummary".
/// </summary>
public sealed class AdhocEmailPrefsModel
{
    private static readonly Dictionary<AdhocEmailMode, string> Names = new()
    {
        [AdhocEmailMode.None] = "none",
        [AdhocEmailMode.PerEvent] = "perEvent",
        [AdhocEmailMode.DailySummary] = "dailySummary",
    };

    public string EmailMode { get; set; } = Names[AdhocEmailMode.DailySummary];

    public static AdhocEmailPrefsModel From(AdhocEmailMode mode) => new() { EmailMode = Names[mode] };

    /// <summary>The mode named by <paramref name="name"/> (exact spelling), or null for anything else.</summary>
    public static AdhocEmailMode? Parse(string? name) =>
        Names.Where(n => n.Value == name).Select(n => (AdhocEmailMode?)n.Key).FirstOrDefault();
}
