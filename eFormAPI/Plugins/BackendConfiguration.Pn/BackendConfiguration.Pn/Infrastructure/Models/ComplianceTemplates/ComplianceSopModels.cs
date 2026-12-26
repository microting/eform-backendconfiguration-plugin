#nullable enable
using System;
using System.IO;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>The PDF (SOP) attached to a ShowPdf field: the name it was uploaded with and when.</summary>
public sealed class ComplianceSopModel
{
    public string FileName { get; set; } = string.Empty;

    public DateTime? UploadedAt { get; set; }
}

/// <summary>A SOP as it is downloaded: the PDF and the name it was uploaded with.</summary>
public sealed record ComplianceSopFile(Stream Content, string FileName);
