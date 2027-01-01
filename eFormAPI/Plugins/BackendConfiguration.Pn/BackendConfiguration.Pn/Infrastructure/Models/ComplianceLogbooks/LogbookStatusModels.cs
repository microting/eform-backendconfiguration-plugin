#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLogbooks;

using System;
using System.Collections.Generic;

/// <summary>
/// One logbook pack on Status (L5): "Logbog · name · udfyldes ved behov". Every number counts the submitted entries
/// of the period on live properties.
/// </summary>
public class LogbookStatusRowModel
{
    public int TemplateId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Live placements on live properties, now.</summary>
    public int PropertyCount { get; set; }

    public int EntryCount { get; set; }

    /// <summary>The entries with at least one deviation (a follow-up hit).</summary>
    public int DeviationCount { get; set; }

    /// <summary>The distinct Adhoc follow-ups of the period's entries that are open now.</summary>
    public int OpenFollowUps { get; set; }
}

/// <summary>One submitted entry of a logbook pack, newest first.</summary>
public class LogbookStatusEntryModel
{
    public int EntryId { get; set; }

    /// <summary>When it was submitted, in Copenhagen time.</summary>
    public DateTime SubmittedAt { get; set; }

    public int PropertyId { get; set; }

    public string PropertyName { get; set; } = string.Empty;

    /// <summary>The worker's initials only.</summary>
    public string? WorkerInitials { get; set; }

    /// <summary>The Adhoc follow-ups the entry's rules made, open or not.</summary>
    public List<int> FollowUpTaskIds { get; set; } = [];

    /// <summary>The ones among <see cref="FollowUpTaskIds"/> that are open now.</summary>
    public List<int> OpenFollowUpTaskIds { get; set; } = [];

    /// <summary><see cref="LogbookEntryStatus.Registered"/> or <see cref="LogbookEntryStatus.FollowUpOpen"/>.</summary>
    public string Status { get; set; } = LogbookEntryStatus.Registered;

    public string? Comment { get; set; }

    /// <summary>The answered fields, in the form's order.</summary>
    public List<LogbookEntryAnswerModel> Answers { get; set; } = [];

    /// <summary>The free photos ("Tilføj kommentar eller billede", LB-G5), oldest first.</summary>
    public List<LogbookEntryPhotoModel> Photos { get; set; } = [];
}

/// <summary>A free photo of an entry, by its get-image names; both null when the upload has no stored file.</summary>
public class LogbookEntryPhotoModel
{
    public int UploadedDataId { get; set; }

    /// <summary>The 700 px image.</summary>
    public string? FileName { get; set; }

    /// <summary>The 300 px thumbnail.</summary>
    public string? ThumbnailFileName { get; set; }
}

/// <summary>An answered field of an entry, as text ("✔" for a ticked box, dates as dd.MM.yyyy, decimal comma).</summary>
public class LogbookEntryAnswerModel
{
    public int FieldId { get; set; }

    public string Label { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    /// <summary>A rule made a follow-up for this field.</summary>
    public bool Deviation { get; set; }
}

/// <summary>The status of an entry: "Registreret" or "Opfølgning åben" (an open follow-up), as the client words it.</summary>
public static class LogbookEntryStatus
{
    public const string Registered = "registered";
    public const string FollowUpOpen = "followUpOpen";
}
