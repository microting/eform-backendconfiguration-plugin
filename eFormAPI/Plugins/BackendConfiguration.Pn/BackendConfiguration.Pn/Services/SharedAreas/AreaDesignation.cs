#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>
/// The "Betegnelse" helper (E1): the designation a new area of a type gets after the type's name, so the second
/// "Slagtesvin" becomes "Slagtesvin 2". The area keeps whatever name it is given; the first area is never renamed
/// "… 1". Server twin of <c>suggestDesignation</c> in the Angular <c>area-name-suggestion.ts</c>, for creates made
/// without the screen (the Ejendomme matrix, N3).
/// </summary>
public static class AreaDesignation
{
    /// <summary>
    /// "" while the property has no area of the type and no sibling holds the bare name; else the lowest n ≥ 2 whose
    /// "<type> n" no sibling holds (a sibling with the bare name counts as number 1). Names are compared under
    /// <see cref="AreaTypeRules.NameKey"/>, so "Slagtesvin-2" holds 2.
    /// </summary>
    public static string Suggest(string typeName, IEnumerable<string> siblingNames, bool propertyHasType)
    {
        var taken = siblingNames.Select(AreaTypeRules.NameKey).ToHashSet();
        var typeKey = AreaTypeRules.NameKey(typeName);
        if (!propertyHasType && !taken.Contains(typeKey))
        {
            return "";
        }

        // The key drops the space, so "<type> n" has the key "<type key>n".
        var n = 2;
        while (taken.Contains(typeKey + n.ToString(CultureInfo.InvariantCulture)))
        {
            n++;
        }

        return n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"Slagtesvin" with "2" is "Slagtesvin 2"; with "" it is "Slagtesvin".</summary>
    public static string WithDesignation(string typeName, string designation) =>
        string.IsNullOrWhiteSpace(designation) ? typeName.Trim() : $"{typeName.Trim()} {designation.Trim()}";
}
