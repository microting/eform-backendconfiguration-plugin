#nullable enable
using System.Collections.Generic;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>
/// The editor's model of one template: its texts per language and its fields in form order. A field without
/// <see cref="ComplianceFieldModel.FieldId"/> is new; a stored field missing from <see cref="Fields"/> is removed.
/// </summary>
public sealed class ComplianceTemplateModel
{
    public int Id { get; set; }
    public ControlTemplateType Type { get; set; }
    public int? FolderId { get; set; }
    public bool IsLocked { get; set; }
    public int? SourceVersion { get; set; }
    public List<ComplianceTextModel> Texts { get; set; } = new();
    public List<ComplianceFieldModel> Fields { get; set; } = new();
}

public sealed class ComplianceTextModel
{
    public int LanguageId { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
}

public sealed class ComplianceFieldModel
{
    public int? FieldId { get; set; }

    /// <summary>The stable key of the field in its template; given by the server.</summary>
    public string? FieldKey { get; set; }

    /// <summary>One of the eight SDK field type names the app renders.</summary>
    public string FieldType { get; set; } = string.Empty;

    public bool Required { get; set; }
    public int DisplayIndex { get; set; }
    public List<ComplianceFieldTextModel> Texts { get; set; } = new();
    public List<ComplianceOptionModel> Options { get; set; } = new();

    /// <summary>Number only.</summary>
    public string? UnitName { get; set; }

    /// <summary>Number only: an invariant number; a decimal comma is accepted and stored as a point.</summary>
    public string? MinValue { get; set; }

    /// <summary>Number only: an invariant number; a decimal comma is accepted and stored as a point.</summary>
    public string? MaxValue { get; set; }

    /// <summary>Number only.</summary>
    public int? DecimalCount { get; set; }

    /// <summary>"Vis feltet": null is always; see ComplianceFrequencyOptions for the values offered.</summary>
    public FieldFrequencyUnit? FrequencyUnit { get; set; }

    public int? FrequencyEvery { get; set; }

    /// <summary>Dropped by a later version of a locked template ("udgået"); read only.</summary>
    public bool Retired { get; set; }

    public List<ComplianceFieldRuleModel> Rules { get; set; } = new();
}

public sealed class ComplianceFieldTextModel
{
    public int LanguageId { get; set; }
    public string? Label { get; set; }
    public string? Description { get; set; }
}

public sealed class ComplianceOptionModel
{
    public int? FieldOptionId { get; set; }

    /// <summary>The option's key, unique within the field; given by the server when empty.</summary>
    public string? Key { get; set; }

    public List<ComplianceOptionTextModel> Texts { get; set; } = new();
}

public sealed class ComplianceOptionTextModel
{
    public int LanguageId { get; set; }
    public string? Text { get; set; }
}

/// <summary>"If the answer ... then ...". Stored only in part 2.</summary>
public sealed class ComplianceFieldRuleModel
{
    public FieldRuleCondition Condition { get; set; }

    /// <summary>An option key (<c>checked</c>/<c>unchecked</c> for a CheckBox) for Equals and NotEquals; else empty.</summary>
    public string? ConditionValue { get; set; }

    public FieldRuleAction Action { get; set; }

    /// <summary>Days (1 to 365) for CreateFollowUp and SendReminder; else empty.</summary>
    public string? ActionValue { get; set; }
}
