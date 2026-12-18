#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Models;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>The names of a control's task, one per language.</summary>
internal static class ControlNames
{
    /// <summary>AreaRuleTranslation.Name, PlanningNameTranslation.Name and ControlTaskLink.WrittenName are varchar(250).</summary>
    internal const int MaxLength = 250;

    /// <summary>The suffix of a control's own points (Task 11): "&lt;control&gt; – egne punkter".</summary>
    internal const string OwnPointsSuffix = "egne punkter";

    private const string Separator = " – ";
    private const string Ellipsis = "…";

    /// <summary>
    /// "&lt;template&gt; – &lt;place&gt;[ – &lt;suffix&gt;]" per language, from the template's names. At most
    /// <see cref="MaxLength"/> characters: the template part is shortened with "…", the place and suffix are kept.
    /// </summary>
    internal static IReadOnlyList<CommonTranslationsModel> Build(IReadOnlyList<(int LanguageId, string Name)> templateNames,
        string? placeName, string? suffix = null)
    {
        var tail = string.Concat(new[] { placeName, suffix }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => Separator + x!.Trim()));
        return templateNames
            .Select(x => new CommonTranslationsModel
            {
                LanguageId = x.LanguageId, Name = Fit((x.Name ?? string.Empty).Trim(), tail), Description = string.Empty
            })
            .ToList();
    }

    private static string Fit(string template, string tail)
    {
        if (template.Length + tail.Length <= MaxLength)
        {
            return template + tail;
        }

        var room = MaxLength - tail.Length - Ellipsis.Length;
        if (room <= 0)
        {
            // A place too long to keep whole: there is nothing left to shorten but the name itself.
            return (template + tail)[..MaxLength];
        }

        return template[..room].TrimEnd() + Ellipsis + tail;
    }
}
