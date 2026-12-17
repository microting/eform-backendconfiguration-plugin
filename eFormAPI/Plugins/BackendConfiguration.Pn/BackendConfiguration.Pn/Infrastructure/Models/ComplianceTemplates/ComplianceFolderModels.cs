#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>One folder of the template tree, with its live subfolders.</summary>
public sealed class ComplianceFolderModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? ParentId { get; set; }
    public int SortOrder { get; set; }
    public bool IsLocked { get; set; }

    /// <summary>Live templates in this folder and in every folder below it.</summary>
    public int TemplateCount { get; set; }

    public List<ComplianceFolderModel> Children { get; set; } = new();
}

public sealed class ComplianceFolderCreateModel
{
    public string Name { get; set; } = string.Empty;
    public int? ParentId { get; set; }
}

public sealed class ComplianceFolderUpdateModel
{
    public string Name { get; set; } = string.Empty;
    public int? ParentId { get; set; }
    public int SortOrder { get; set; }
}
