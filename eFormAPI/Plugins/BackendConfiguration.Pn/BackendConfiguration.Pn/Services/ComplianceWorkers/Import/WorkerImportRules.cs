#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers.Import;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
using ComplianceWorkerGroups;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>What the row check reads, read once per call (spec "Row check").</summary>
internal sealed class WorkerImportLookup
{
    public required IReadOnlyList<(int Id, string Key, string Name)> Roles { get; init; }
    public required int? DefaultRoleId { get; init; }
    public required IReadOnlyList<(int Id, string Name)> Groups { get; init; }
    public required IReadOnlyList<(int Id, string Name)> Properties { get; init; }
    public required IReadOnlyList<string> LanguageCodes { get; init; }

    /// <summary>The E.164 numbers of live workers, active or resigned.</summary>
    public required IReadOnlySet<string> Phones { get; init; }

    /// <summary>The trimmed employee numbers of active workers (R9's rule).</summary>
    public required IReadOnlySet<string> EmployeeNos { get; init; }

    /// <summary>
    /// The names of live SDK sites, ignoring case as the database compares them: Opret refuses a worker whose
    /// "first last" is one of them ("TheEmployeeAlreadyExist").
    /// </summary>
    public IReadOnlySet<string> SiteNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One issue of a row: an Opret refusal key or an import code, with the name it is about.</summary>
internal sealed record WorkerImportIssue(string Code, bool IsError, string? Value = null);

/// <summary>A checked row: its status, what the preview shows, and the model Opret gets when it is Klar.</summary>
internal sealed class WorkerImportCheckedRow
{
    public required WorkerImportFileRow Row { get; init; }
    public required string Status { get; init; }
    public required WorkerSaveModel Model { get; init; }
    public required string? RoleName { get; init; }
    public required List<string> Groups { get; init; }
    public required List<string> Properties { get; init; }
    public required List<WorkerImportIssue> Issues { get; init; }

    /// <summary>"Timeregistrering = Ja": switched on after Opret (open question 1, B).</summary>
    public bool TimeRegistration { get; init; }
}

internal static class WorkerImportStatuses
{
    public const string Ok = "ok";
    public const string Error = "error";
    public const string Exists = "exists";
}

/// <summary>
/// "Importér medarbejdere" (N6), the row check, pure. Opret's own rules run as they are (<see cref="WorkerValidation"/>,
/// R9's Lønnummer rule, the no-group note); this class adds only what a file can get wrong: formats, names that match
/// nothing, and numbers twice in the file. A missing group is a warning (M8).
/// </summary>
internal static class WorkerImportRules
{
    private const string DefaultLanguage = "da";
    private static readonly string[] HireDateFormats =
        ["dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "d.M.yyyy", "dd/MM/yyyy", "d/M/yyyy"];

    public static List<WorkerImportCheckedRow> Check(IReadOnlyList<WorkerImportFileRow> rows, WorkerImportLookup lookup)
    {
        var phonesAbove = new HashSet<string>(StringComparer.Ordinal);
        var employeeNosAbove = new HashSet<string>(StringComparer.Ordinal);
        var namesAbove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WorkerImportCheckedRow>(rows.Count);
        foreach (var row in rows)
        {
            result.Add(CheckRow(row, lookup, phonesAbove, employeeNosAbove, namesAbove));
        }

        return result;
    }

    private static WorkerImportCheckedRow CheckRow(WorkerImportFileRow row, WorkerImportLookup lookup,
        HashSet<string> phonesAbove, HashSet<string> employeeNosAbove, HashSet<string> namesAbove)
    {
        var issues = new List<WorkerImportIssue>();
        void Error(string code, string? value = null) => issues.Add(new WorkerImportIssue(code, true, value));
        void Warning(string code, string? value = null) => issues.Add(new WorkerImportIssue(code, false, value));

        var phoneText = row[WorkerImportColumn.Phone];
        var phone = ToE164(phoneText);
        var email = row[WorkerImportColumn.Email];
        var employeeNo = row[WorkerImportColumn.EmployeeNo];
        var hireDate = HireDate(row[WorkerImportColumn.HireDate], out var hireDateInvalid);
        var role = Role(row[WorkerImportColumn.Role], lookup, out var roleName);
        var groups = Names(row[WorkerImportColumn.Groups]);
        var properties = Names(row[WorkerImportColumn.Properties]);
        var period = row[WorkerImportColumn.ReferencePeriod];
        int? periodMonths = int.TryParse(period, NumberStyles.Integer, CultureInfo.InvariantCulture, out var months)
            ? months
            : null;

        var groupIds = new List<int>();
        var unknownGroups = new List<string>();
        foreach (var name in groups)
        {
            var match = lookup.Groups.Where(x => WorkerGroupNames.Same(x.Name, name)).Select(x => (int?)x.Id)
                .FirstOrDefault();
            if (match is { } id)
            {
                groupIds.Add(id);
            }
            else
            {
                unknownGroups.Add(name);
            }
        }

        var propertyIds = new List<int>();
        var propertyErrors = new List<WorkerImportIssue>();
        foreach (var name in properties)
        {
            var matches = lookup.Properties.Where(x => WorkerGroupNames.Same(x.Name, name)).ToList();
            switch (matches.Count)
            {
                case 1:
                    propertyIds.Add(matches[0].Id);
                    break;
                case 0:
                    propertyErrors.Add(new WorkerImportIssue(WorkerImportIssueCodes.PropertyNotFound, true, name));
                    break;
                default:
                    propertyErrors.Add(new WorkerImportIssue(WorkerImportIssueCodes.PropertyAmbiguous, true, name));
                    break;
            }
        }

        var language = Language(row[WorkerImportColumn.Language], lookup.LanguageCodes);
        var model = new WorkerSaveModel
        {
            FirstName = row[WorkerImportColumn.FirstName],
            LastName = row[WorkerImportColumn.LastName],
            PhoneNumber = phone ?? phoneText,
            Email = email.Length == 0 ? null : email,
            EmployeeNo = employeeNo,
            LanguageCode = language ?? DefaultLanguage,
            RoleId = role ?? (roleName == null ? lookup.DefaultRoleId : null),
            HireDate = hireDate,
            ReferencePeriodMonths = periodMonths,
            PropertyIds = propertyIds.Distinct().ToList(),
            TagIds = groupIds.Distinct().ToList()
        };

        // Opret's rules, in Opret's order (names, mobile, hire date, properties, 48 t).
        foreach (var key in WorkerValidation.Save(model, isCreate: true))
        {
            if (key == ComplianceWorkerErrors.ReferencePeriodInvalid)
            {
                continue;
            }

            // A date or property that is there but wrong gets its own text below, not also "missing".
            if ((key == ComplianceWorkerErrors.HireDateRequired && hireDateInvalid)
                || (key == ComplianceWorkerErrors.PropertyRequired && properties.Count > 0))
            {
                continue;
            }

            Error(key);
        }

        if (phoneText.Length > 0 && phone == null)
        {
            Error(WorkerImportIssueCodes.PhoneInvalid);
        }

        if (email.Length > 0 && !EmailValid(email))
        {
            Error(WorkerImportIssueCodes.EmailInvalid);
        }

        if (hireDateInvalid)
        {
            Error(WorkerImportIssueCodes.HireDateInvalid);
        }

        if (roleName != null && role == null)
        {
            Error(WorkerImportIssueCodes.RoleNotFound, roleName);
        }

        if (groups.Count == 0)
        {
            Warning(ComplianceWorkerErrors.NoGroup);
        }

        foreach (var name in unknownGroups)
        {
            Warning(WorkerImportIssueCodes.GroupNotFound, name);
        }

        var languageText = row[WorkerImportColumn.Language];
        if (languageText.Length > 0 && language == null)
        {
            Error(WorkerImportIssueCodes.LanguageNotFound, languageText);
        }

        issues.AddRange(propertyErrors);
        var timeRegistration = row[WorkerImportColumn.TimeRegistration];
        if (timeRegistration.Length > 0)
        {
            if (!IsYes(timeRegistration) && !IsNo(timeRegistration))
            {
                Error(WorkerImportIssueCodes.TimeRegistrationInvalid);
            }
        }

        if (period.Length > 0 && periodMonths is not (4 or 12))
        {
            Error(WorkerImportIssueCodes.ReferencePeriodInvalid);
        }

        if (phone != null && !phonesAbove.Add(phone))
        {
            Error(WorkerImportIssueCodes.PhoneTwiceInFile);
        }

        if (employeeNo.Length > 0 && (lookup.EmployeeNos.Contains(employeeNo) || !employeeNosAbove.Add(employeeNo)))
        {
            Error(ComplianceWorkerErrors.EmployeeNoInUse, employeeNo);
        }

        var exists = phone != null && lookup.Phones.Contains(phone);

        // Opret's name rule (CreateDeviceUser refuses a live site named "first last", "TheEmployeeAlreadyExist"), so a
        // row is not Klar and then fails at commit. Only rows that would be created count: a row that is skipped or
        // already has an error makes no worker, so it neither clashes nor blocks a later row of the same name.
        if (!exists && !issues.Any(x => x.IsError) && FullName(model) is { } fullName)
        {
            if (lookup.SiteNames.Contains(fullName))
            {
                Error(WorkerImportIssueCodes.NameInUse, fullName);
            }
            else if (!namesAbove.Add(fullName))
            {
                Error(WorkerImportIssueCodes.NameTwiceInFile, fullName);
            }
        }

        var status = WorkerImportStatuses.Ok;
        if (exists)
        {
            status = WorkerImportStatuses.Exists;
        }
        else if (issues.Any(x => x.IsError))
        {
            status = WorkerImportStatuses.Error;
        }

        return new WorkerImportCheckedRow
        {
            Row = row,
            Status = status,
            Model = model,
            RoleName = ShownRoleName(role, roleName, lookup),
            Groups = groups,
            Properties = properties,
            Issues = exists ? [new WorkerImportIssue(WorkerImportIssueCodes.Exists, false)] : issues,
            TimeRegistration = IsYes(timeRegistration)
        };
    }

    /// <summary>
    /// The mobile as E.164, the shared save's rule: spaces, dashes, dots and brackets dropped, a leading 00 is +,
    /// 8 digits not starting with 0 are Danish (+45). Null when it is not a number the shared save accepts.
    /// </summary>
    public static string? ToE164(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var compact = new string(phone.Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '.' or '(' or ')'))
            .ToArray());
        if (compact.StartsWith("00", StringComparison.Ordinal))
        {
            compact = "+" + compact[2..];
        }
        else if (compact.Length == 8 && compact[0] != '0' && compact.All(char.IsAsciiDigit))
        {
            compact = "+45" + compact;
        }

        return compact.Length is >= 8 and <= 16 && compact[0] == '+' && compact[1] != '0'
               && compact.Skip(1).All(char.IsAsciiDigit)
               && (!compact.StartsWith("+45", StringComparison.Ordinal) || compact.Length == 11)
            ? compact
            : null;
    }

    /// <summary>The site name Opret gives the worker ("first last", each trimmed), or null when a name is missing.</summary>
    public static string? FullName(WorkerSaveModel model)
    {
        var first = model.FirstName?.Trim() ?? "";
        var last = model.LastName?.Trim() ?? "";
        return first.Length == 0 || last.Length == 0 ? null : $"{first} {last}";
    }

    /// <summary>"Ja" / "Nej" (also yes/no, true/false, 1/0), ignoring case.</summary>
    private static bool IsYes(string text) =>
        text.Trim().ToLowerInvariant() is "ja" or "j" or "yes" or "y" or "true" or "1" or "x";

    private static bool IsNo(string text) => text.Trim().ToLowerInvariant() is "nej" or "n" or "no" or "false" or "0";

    /// <summary>dd-mm-yyyy (also d-m-yyyy, with "." or "/"); null and not invalid when the cell is empty.</summary>
    private static DateOnly? HireDate(string text, out bool invalid)
    {
        invalid = false;
        if (text.Length == 0)
        {
            return null;
        }

        if (DateOnly.TryParseExact(text, HireDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        invalid = true;
        return null;
    }

    /// <summary>The role by name or key, ignoring case (X5); <paramref name="name"/> is the cell, or null when empty.</summary>
    /// <summary>The role the row gets, as "Tjek rækker" shows it: the match, else the text, else the default role.</summary>
    private static string? ShownRoleName(int? role, string? text, WorkerImportLookup lookup)
    {
        if (role is { } roleId)
        {
            return lookup.Roles.First(x => x.Id == roleId).Name;
        }

        return text ?? lookup.Roles.FirstOrDefault(x => x.Id == lookup.DefaultRoleId).Name;
    }

    private static int? Role(string text, WorkerImportLookup lookup, out string? name)
    {
        name = text.Length == 0 ? null : text;
        return name == null
            ? null
            : lookup.Roles.Where(x => WorkerGroupNames.Same(x.Name, text) || WorkerGroupNames.Same(x.Key, text))
                .Select(x => (int?)x.Id).FirstOrDefault();
    }

    /// <summary>An active language code, ignoring case; a short one ("en") matches the one code that starts with it.</summary>
    private static string? Language(string text, IReadOnlyList<string> codes)
    {
        if (text.Length == 0)
        {
            return DefaultLanguage;
        }

        var exact = codes.FirstOrDefault(x => string.Equals(x, text, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return exact;
        }

        var prefixed = codes.Where(x => x.StartsWith(text + "-", StringComparison.OrdinalIgnoreCase)).ToList();
        return prefixed.Count == 1 ? prefixed[0] : null;
    }

    /// <summary>The names of a cell, ";" between them, trimmed, empty ones and repeats (ignoring case) left out.</summary>
    private static List<string> Names(string text) =>
        text.Split(';').Select(WorkerGroupNames.Normalize).Where(x => x.Length > 0)
            .DistinctBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    private static bool EmailValid(string email)
    {
        if (email.Contains(' ') || !MailAddress.TryCreate(email, out var address))
        {
            return false;
        }

        var host = address.Host;
        return address.Address == email && host.Contains('.') && !host.StartsWith('.') && !host.EndsWith('.');
    }
}
