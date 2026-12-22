#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;

/// <summary>A control report to save to the archive: the report's choices, its name, its archive folder and whether it updates itself monthly.</summary>
public sealed class SaveControlReportModel : ControlReportSpecModel
{
    /// <summary>1 to 250 characters after trimming.</summary>
    public string Name { get; set; } = "";

    /// <summary>A live archive folder the caller can write to.</summary>
    public int ArchiveFolderId { get; set; }

    /// <summary>Only for YearToDate and the current calendar year.</summary>
    public bool AutoUpdate { get; set; }
}

/// <summary>The body of <c>PUT reports/saved/{id}/auto-update</c>.</summary>
public sealed class SavedControlReportAutoUpdateModel
{
    public bool On { get; set; }
}

/// <summary>A saved control report as the "Gemt i Arkivet" list shows it.</summary>
public sealed class SavedControlReportModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string SetName { get; set; } = "";

    public int ArchiveFolderId { get; set; }

    public string ArchiveFolderName { get; set; } = "";

    /// <summary>"År til dato", "Kalenderår 2026" or "01.02.2026 – 31.03.2026".</summary>
    public string PeriodText { get; set; } = "";

    public bool AutoUpdate { get; set; }

    /// <summary>
    /// Turning auto-update on would be accepted: the report is not stopped, and its period still grows (År til dato or
    /// the current calendar year). The same rule as the 409 of <c>PUT reports/saved/{id}/auto-update</c>.
    /// </summary>
    public bool MayAutoUpdate { get; set; }

    /// <summary>The 1st of the month the next update runs; null when it does not update itself.</summary>
    public DateTime? NextRunOn { get; set; }

    /// <summary>Auto-update is off and an open file was deleted, or the report's folder is gone.</summary>
    public bool Stopped { get; set; }

    /// <summary>"Opdateres ikke længere: filen er slettet" when <see cref="Stopped"/>, else null.</summary>
    public string? StoppedText { get; set; }

    /// <summary>
    /// The report's in-scope properties now (the set's live properties, less the unchosen): one file each is expected.
    /// </summary>
    public int ExpectedFiles { get; set; }

    /// <summary>
    /// How many of the <see cref="ExpectedFiles"/> properties have a file. Fewer means a save was cut short or a
    /// property was not reached yet; the list then shows "n af m ejendomme".
    /// </summary>
    public int ArchivedFiles { get; set; }

    /// <summary>One per property and year, by property name and year.</summary>
    public List<SavedControlReportFileModel> Files { get; set; } = [];
}

/// <summary>The archive file of one property and year of a saved report.</summary>
public sealed class SavedControlReportFileModel
{
    public string PropertyName { get; set; } = "";

    public string? Chr { get; set; }

    public int Year { get; set; }

    public int FileId { get; set; }

    public int UpdateCount { get; set; }

    /// <summary>The last day the file covers.</summary>
    public DateTime LastCutOff { get; set; }

    /// <summary>The year is finished, or the property left the set.</summary>
    public bool Closed { get; set; }

    /// <summary>The archive file (or its content) was deleted.</summary>
    public bool Deleted { get; set; }
}
