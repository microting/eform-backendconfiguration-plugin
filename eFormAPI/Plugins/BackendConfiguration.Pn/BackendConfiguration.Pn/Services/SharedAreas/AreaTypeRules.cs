#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>Why a type's default module was not given to a new area (spec §2).</summary>
public enum DefaultSkip
{
    /// <summary>The property does not offer the module.</summary>
    NotOnProperty,

    /// <summary>The parent area does not use the module.</summary>
    NotOnParent,

    /// <summary>The type's kind may not carry the module (<see cref="AreaTypeRules.AllowedDefaults"/>).</summary>
    NotForKind
}

/// <summary>A default module of a type that a new area did not get, and why.</summary>
public readonly record struct SkippedDefault(LocationModule Module, DefaultSkip Reason);

/// <summary>
/// The rules of the customer's area types (spec §1): one name key per type, the eight eBoard colours, and which
/// default modules each kind of type may carry.
/// </summary>
public static class AreaTypeRules
{
    /// <summary>The eBoard colours, lowercase.</summary>
    public static IReadOnlyList<string> Palette { get; } =
        ["#d04d4d", "#5ba8ff", "#fd9b6b", "#9588fd", "#fff286", "#e6cfff", "#ff88cf", "#bfd8ff"];

    /// <summary>The modules some property can offer in this release, in enum order.</summary>
    public static IReadOnlyList<LocationModule> OfferedDefaults { get; } =
        [LocationModule.Compliance, LocationModule.TailBite];

    /// <summary>
    /// "Fare stald", "Fare-Stald ", "fare_stald", "Fare.stald" and "FARESTALD" are one type: lowercase, without white
    /// space, dashes, underscores and full stops (Skallen's key).
    /// </summary>
    public static string NameKey(string name) =>
        string.Concat(name.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '_' or '.')));

    /// <summary>Null or empty is no colour; a palette colour in any case is its lowercase form; anything else is refused.</summary>
    public static string? NormaliseColor(string? color)
    {
        if (string.IsNullOrEmpty(color))
        {
            return null;
        }

        return Palette.FirstOrDefault(x => string.Equals(x, color, StringComparison.OrdinalIgnoreCase))
               ?? throw ComplianceRequestException.BadRequest(AreaTypeErrors.ColorInvalid);
    }

    /// <summary>The defaults a type of the kind may carry: Halebid and eBoard only on a stable type. In enum order.</summary>
    public static IReadOnlyList<LocationModule> AllowedDefaults(PropertyLocationKind kind) =>
        OfferedDefaults
            .Where(m => kind == PropertyLocationKind.Stable || m is not (LocationModule.TailBite or LocationModule.Board))
            .ToList();

    /// <summary>A type is a stable, a room or an outdoor area; never the property's root.</summary>
    public static bool IsTypeKind(PropertyLocationKind kind) =>
        kind is PropertyLocationKind.Stable or PropertyLocationKind.Room or PropertyLocationKind.Outdoor;
}
