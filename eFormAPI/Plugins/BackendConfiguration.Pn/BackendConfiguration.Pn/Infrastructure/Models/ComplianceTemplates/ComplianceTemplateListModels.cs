#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>The list's filters; each one left empty does not filter.</summary>
public sealed class ComplianceTemplateListRequest
{
    /// <summary>The folder and every folder below it, as the tree counts them.</summary>
    public int? FolderId { get; set; }

    public ControlTemplateType? Type { get; set; }

    /// <summary>Part of the Danish name, case ignored.</summary>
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
}
