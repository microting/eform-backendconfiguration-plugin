#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers.Import;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>The twelve columns of the import file (Skallen "Sådan skal filen se ud"), in the template's order.</summary>
internal enum WorkerImportColumn
{
    FirstName,
    LastName,
    Phone,
    Email,
    EmployeeNo,
    HireDate,
    Role,
    Groups,
    Language,
    Properties,
    TimeRegistration,
    ReferencePeriod
}

internal static class WorkerImportColumns
{
    private static readonly (WorkerImportColumn Column, string Header)[] Headers =
    [
        (WorkerImportColumn.FirstName, "Fornavn"),
        (WorkerImportColumn.LastName, "Efternavn"),
        (WorkerImportColumn.Phone, "Mobilnummer"),
        (WorkerImportColumn.Email, "E-mail"),
        (WorkerImportColumn.EmployeeNo, "Lønnummer"),
        (WorkerImportColumn.HireDate, "Ansættelsesdato"),
        (WorkerImportColumn.Role, "Rolle"),
        (WorkerImportColumn.Groups, "Medarbejdergruppe"),
        (WorkerImportColumn.Language, "Sprog"),
        (WorkerImportColumn.Properties, "Ejendomme"),
        (WorkerImportColumn.TimeRegistration, "Timeregistrering"),
        (WorkerImportColumn.ReferencePeriod, "48 t-periode")
    ];

    /// <summary>Without these a row cannot pass Opret (HIRE: the hire date is required on Opret).</summary>
    public static readonly IReadOnlyList<WorkerImportColumn> Required =
    [
        WorkerImportColumn.FirstName, WorkerImportColumn.LastName, WorkerImportColumn.Phone,
        WorkerImportColumn.HireDate, WorkerImportColumn.Properties
    ];

    public static IReadOnlyList<string> AllHeaders { get; } = Headers.Select(x => x.Header).ToList();

    public static string Header(WorkerImportColumn column) => Headers.Single(x => x.Column == column).Header;

    /// <summary>A header of row 1, ignoring case, spaces and hyphens ("48 t periode", "e-mail", "EMAIL").</summary>
    public static WorkerImportColumn? FromHeader(string? text)
    {
        var key = Key(text);
        foreach (var (column, header) in Headers)
        {
            if (Key(header) == key)
            {
                return column;
            }
        }

        return null;
    }

    private static string Key(string? text) =>
        new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '﻿').ToArray())
            .ToLowerInvariant();
}

/// <summary>The localization keys of the import's file and call refusals (Resources/localization.json).</summary>
internal static class WorkerImportErrors
{
    public const string FileUnreadable = "ComplianceWorkerImportFileUnreadable";
    public const string FileTooLarge = "ComplianceWorkerImportFileTooLarge";
    public const string TooManyRows = "ComplianceWorkerImportTooManyRows";
    public const string MissingColumns = "ComplianceWorkerImportMissingColumns";

    /// <summary>A note after a failed row whose worker Opret kept (R9).</summary>
    public const string Partial = "ComplianceWorkerImportPartial";

    /// <summary>The worker was created, but switching time registration on failed. Nothing is rolled back.</summary>
    public const string TimeRegistrationNotSaved = "ComplianceWorkerImportTimeRegistrationNotSaved";
}

/// <summary>
/// The import's own issue codes (Opret's refusals keep their ComplianceWorker… keys); the server localises each as
/// "ComplianceWorkerImport‹code›".
/// </summary>
internal static class WorkerImportIssueCodes
{
    public const string PhoneInvalid = "PhoneInvalid";
    public const string EmailInvalid = "EmailInvalid";
    public const string HireDateInvalid = "HireDateInvalid";
    public const string RoleNotFound = "RoleNotFound";
    public const string GroupNotFound = "GroupNotFound";
    public const string LanguageNotFound = "LanguageNotFound";
    public const string PropertyNotFound = "PropertyNotFound";
    public const string PropertyAmbiguous = "PropertyAmbiguous";
    public const string TimeRegistrationInvalid = "TimeRegistrationInvalid";
    public const string ReferencePeriodInvalid = "ReferencePeriodInvalid";
    public const string PhoneTwiceInFile = "PhoneTwiceInFile";

    /// <summary>Opret's "TheEmployeeAlreadyExist": a live SDK site already has the full name.</summary>
    public const string NameInUse = "NameInUse";

    /// <summary>The same full name on two rows: Opret would refuse the second.</summary>
    public const string NameTwiceInFile = "NameTwiceInFile";
    public const string Exists = "Exists";
}
