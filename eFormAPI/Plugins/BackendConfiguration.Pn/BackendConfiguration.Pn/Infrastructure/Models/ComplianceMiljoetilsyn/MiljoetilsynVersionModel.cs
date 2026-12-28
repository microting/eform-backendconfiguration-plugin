#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;

/// <summary>The "Ny version N af Miljøtilsyn" banner on Egenkontrol › Program (E5).</summary>
public sealed class MiljoetilsynVersionModel
{
    /// <summary>True when the banner is shown: see <c>MiljoetilsynVersionService.GetAsync</c>.</summary>
    public bool Show { get; set; }

    /// <summary>The locked set's published version (<c>ControlSet.SourceVersion</c>); 0 before the first publish.</summary>
    public int Version { get; set; }

    /// <summary>The Danish names of the templates the version added, in the set's order.</summary>
    public List<string> NewTemplateNames { get; set; } = new();
}
