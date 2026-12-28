#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>What the server accepts in a control set: its texts and its list of templates. Pure; no database.</summary>
internal static class ControlSetValidator
{
    internal const int NameMaxLength = 250;
    internal const int DescriptionMaxLength = 1000;

    /// <summary>The fallback rhythms offered (RepeatType, RepeatEvery): Week 1-4, Month 1/3/6, Year 1.</summary>
    internal static readonly IReadOnlyList<(int RepeatType, int RepeatEvery)> Fallbacks =
    [
        (2, 1), (2, 2), (2, 3), (2, 4),
        (3, 1), (3, 3), (3, 6),
        (4, 1)
    ];

    internal static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= NameMaxLength;

    /// <summary>The error keys of a set's name and description; empty when both are accepted.</summary>
    internal static List<string> ValidateTexts(ControlSetCreateModel model)
    {
        var errors = new List<string>();
        if (!IsValidName(model.Name))
        {
            errors.Add(ComplianceControlSetErrors.SetNameInvalid);
        }

        if (model.Description?.Trim().Length > DescriptionMaxLength)
        {
            errors.Add(ComplianceControlSetErrors.SetDescriptionTooLong);
        }

        return errors;
    }

    /// <summary>Both empty, or both set to one of <see cref="Fallbacks"/>.</summary>
    internal static bool IsValidFallback(int? repeatType, int? repeatEvery) =>
        (repeatType, repeatEvery) switch
        {
            (null, null) => true,
            ({ } type, { } every) => Fallbacks.Contains((type, every)),
            _ => false
        };

    /// <summary>
    /// What the set editor offers. The Miljøtilsyn-only values (selected stall sections, tank kinds; E3) are set by
    /// Microting's locked set alone, so a set the customer saves may not carry them.
    /// </summary>
    private static readonly HashSet<ControlAppliesTo> EditorAppliesTo =
    [
        ControlAppliesTo.Property, ControlAppliesTo.EachStable, ControlAppliesTo.EachRoom, ControlAppliesTo.EachOutdoor
    ];

    /// <summary>The error keys of a set's list of templates, each key once; empty when the list is accepted.</summary>
    internal static List<string> ValidateTemplates(IReadOnlyList<ControlSetTemplateModel> templates)
    {
        var errors = new List<string>();
        if (templates.Any(x => !EditorAppliesTo.Contains(x.AppliesTo)))
        {
            errors.Add(ComplianceControlSetErrors.AppliesToInvalid);
        }

        if (templates.Any(x => !IsValidFallback(x.FallbackRepeatType, x.FallbackRepeatEvery)))
        {
            errors.Add(ComplianceControlSetErrors.FallbackInvalid);
        }

        if (templates.GroupBy(x => (x.ControlTemplateId, x.AppliesTo)).Any(g => g.Count() > 1))
        {
            errors.Add(ComplianceControlSetErrors.TemplateTwice);
        }

        return errors;
    }
}
