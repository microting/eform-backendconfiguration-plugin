using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>
/// One field of a template as the app draws it: the six values the app gets
/// from <c>EventsGrpcService.MapToFormField</c>, plus the unit, limits and
/// decimal count the template's field carries.
/// </summary>
public sealed class CompliancePreviewFieldModel
{
    public int Id { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FieldType { get; set; } = string.Empty;
    public bool Required { get; set; }
    public List<string> Options { get; set; } = new();
    public string? UnitName { get; set; }
    public string? MinValue { get; set; }
    public string? MaxValue { get; set; }
    public int? DecimalCount { get; set; }

    /// <summary>ShowPdf only: whether a PDF (SOP) is attached; left out for every other type.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public bool? HasSop { get; set; }

    /// <summary>The label with the unit in brackets when the field has a unit.</summary>
    public string DisplayLabel { get; set; } = string.Empty;
}
