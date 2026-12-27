#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>The list's filters; each one left empty does not filter.</summary>
public sealed class ComplianceTemplateListRequest
{
    /// <summary>The folder and every folder below it, as the tree counts them.</summary>
    public int? FolderId { get; set; }

    /// <summary>"Uden mappe": only templates without a live folder. Ignored when <see cref="FolderId"/> is given.</summary>
    public bool WithoutFolder { get; set; }

    public ControlTemplateType? Type { get; set; }

    /// <summary>Part of the Danish name or of a Danish field label, case ignored.</summary>
    public string? Search { get; set; }
}

public sealed class ComplianceTemplateListItemModel
{
    public int Id { get; set; }
    public ControlTemplateType Type { get; set; }

    /// <summary>The Danish name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The Danish labels of the first two fields, in form order.</summary>
    public List<string> FirstFieldLabels { get; set; } = new();

    public int? FolderId { get; set; }
    public string? FolderName { get; set; }
    public int FieldCount { get; set; }
    public bool IsLocked { get; set; }

    /// <summary>"Bruges på N ejendomme": live properties with a control of the template that is not closed.</summary>
    public int PropertyCount { get; set; }

    /// <summary>"· M med egne punkter": of those, the properties with own points for the template.</summary>
    public int OwnPointsPropertyCount { get; set; }
}

/// <summary>"Flyt til mappe": the templates go into the folder, or out of every folder when it is null.</summary>
public sealed class ComplianceTemplateMoveModel
{
    public List<int> TemplateIds { get; set; } = new();
    public int? FolderId { get; set; }
}

/// <summary>One property a template is used on.</summary>
public sealed class ComplianceTemplateUsageModel
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = string.Empty;
    public bool HasOwnPoints { get; set; }
}

public sealed class ComplianceTemplateCreateModel
{
    /// <summary>The Danish name.</summary>
    public string Name { get; set; } = string.Empty;

    public ControlTemplateType Type { get; set; }
    public int? FolderId { get; set; }
}

public sealed class ComplianceTemplateCopyModel
{
    public int? FolderId { get; set; }

    /// <summary>
    /// "Kopiér som …": the copy's type. Null (today's callers) copies as the source's type. Another type than the
    /// source's must be creatable: a scheduled control, or a Logbook while the logbook switch is on.
    /// </summary>
    public ControlTemplateType? TargetType { get; set; }
}
