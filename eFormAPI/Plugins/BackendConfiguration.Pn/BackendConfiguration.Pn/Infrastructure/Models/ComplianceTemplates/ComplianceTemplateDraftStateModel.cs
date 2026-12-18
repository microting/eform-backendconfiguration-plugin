#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>What the editor reads on open: the template's draft, and whether live controls use the template.</summary>
public sealed class ComplianceTemplateDraftStateModel
{
    /// <summary>
    /// A control that is not closed uses the template: "Gem" writes the draft, because a save to the form would be
    /// refused (409).
    /// </summary>
    public bool InUse { get; set; }

    /// <summary>The draft, or null when the template has none.</summary>
    public ComplianceTemplateModel? Draft { get; set; }
}
