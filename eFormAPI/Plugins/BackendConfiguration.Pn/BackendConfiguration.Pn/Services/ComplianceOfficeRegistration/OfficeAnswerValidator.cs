#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;

/// <summary>One refusal: its localization key and the label of the field it is about (null for the round's own).</summary>
internal sealed record OfficeAnswerError(string Key, string? Label);

/// <summary>A field the office marked "Afvigelse", with its (trimmed) note.</summary>
internal sealed record OfficeDeviation(int FieldId, string Note);

/// <summary>
/// The outcome: the refusals (none = valid), the value of each answered field as the app stores it (an empty answer
/// is not in it, so it is not sent), and the deviations.
/// </summary>
internal sealed record OfficeAnswerValidation(
    IReadOnlyList<OfficeAnswerError> Errors,
    IReadOnlyDictionary<int, string> Values,
    IReadOnlyList<OfficeDeviation> Deviations);

/// <summary>
/// Checks the office's answers to one round against the round's fields and puts each value in the app's format:
/// Number invariant ("2,5" → "2.5"), CheckBox "checked"/"unchecked", SingleSelect an option key, MultiSelect keys
/// joined by "|", Date "yyyy-MM-dd". A Picture is never required here and takes no value (a photo is taken in the
/// app); every other field type the office cannot answer is treated the same way. Pure.
/// </summary>
internal static class OfficeAnswerValidator
{
    /// <summary>The width of a note: the registration's and a deviation's (ControlRuleHit.Text).</summary>
    public const int NoteMaxLength = 1000;

    private const string CheckBoxChecked = "checked";
    private const string CheckBoxUnchecked = "unchecked";

    /// <summary>The field types the office answers: the ones the app renders, minus Picture.</summary>
    private static readonly HashSet<string> Fillable =
    [
        FieldTypes.Text, FieldTypes.Number, FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect,
        FieldTypes.Date, FieldTypes.Comment
    ];

    public static bool OfficeCanFill(string? fieldType) => fieldType != null && Fillable.Contains(fieldType);

    public static OfficeAnswerValidation Validate(IReadOnlyList<OfficeRegistrationFieldModel> fields,
        IReadOnlyList<OfficeRegistrationAnswerModel>? answers, string? note)
    {
        var errors = new List<OfficeAnswerError>();
        var values = new Dictionary<int, string>();
        var deviations = new List<OfficeDeviation>();

        if ((note?.Trim().Length ?? 0) > NoteMaxLength)
        {
            errors.Add(new OfficeAnswerError(ComplianceOfficeRegistrationErrors.NoteTooLong, null));
        }

        var known = fields.Select(x => x.FieldId).ToHashSet();
        answers ??= [];
        if (answers.Any(x => !known.Contains(x.FieldId)))
        {
            errors.Add(new OfficeAnswerError(ComplianceOfficeRegistrationErrors.UnknownField, null));
        }

        // One answer per field: the first counts.
        var answerOf = answers.GroupBy(x => x.FieldId).ToDictionary(g => g.Key, g => g.First());
        foreach (var field in fields)
        {
            var answer = answerOf.GetValueOrDefault(field.FieldId);
            if (answer is { Deviation: true })
            {
                var deviationNote = answer.DeviationNote?.Trim() ?? "";
                if (deviationNote.Length == 0)
                {
                    errors.Add(new OfficeAnswerError(ComplianceOfficeRegistrationErrors.DeviationNoteRequired,
                        field.Label));
                }
                else if (deviationNote.Length > NoteMaxLength)
                {
                    errors.Add(new OfficeAnswerError(ComplianceOfficeRegistrationErrors.NoteTooLong, field.Label));
                }
                else
                {
                    deviations.Add(new OfficeDeviation(field.FieldId, deviationNote));
                }
            }

            if (!field.OfficeCanFill)
            {
                continue;
            }

            var (value, error) = Canonical(field, answer?.Value?.Trim() ?? "");
            if (error != null)
            {
                errors.Add(new OfficeAnswerError(error, field.Label));
            }
            else if (field.Required
                     && (value == null || (field.FieldType == FieldTypes.CheckBox && value == CheckBoxUnchecked)))
            {
                errors.Add(new OfficeAnswerError(ComplianceOfficeRegistrationErrors.FieldRequired, field.Label));
            }
            else if (value != null)
            {
                values[field.FieldId] = value;
            }
        }

        return new OfficeAnswerValidation(errors, values, deviations);
    }

    /// <summary>The stored value (null when nothing was answered), or the key of why the answer is refused.</summary>
    private static (string? Value, string? Error) Canonical(OfficeRegistrationFieldModel field, string raw)
    {
        if (raw.Length == 0)
        {
            return (null, null);
        }

        switch (field.FieldType)
        {
            case FieldTypes.Number:
                return decimal.TryParse(raw.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var number)
                    ? (number.ToString(CultureInfo.InvariantCulture), null)
                    : (null, ComplianceOfficeRegistrationErrors.FieldNotNumber);

            case FieldTypes.CheckBox:
                return raw.ToLowerInvariant() switch
                {
                    "1" or "true" or CheckBoxChecked => (CheckBoxChecked, null),
                    "0" or "false" or CheckBoxUnchecked => (CheckBoxUnchecked, null),
                    _ => (null, ComplianceOfficeRegistrationErrors.FieldInvalidValue)
                };

            case FieldTypes.SingleSelect:
                return field.Options.Any(x => x.Key == raw) ? (raw, null) : (null, ComplianceOfficeRegistrationErrors.FieldUnknownOption);

            case FieldTypes.MultiSelect:
                var options = field.Options.Select(x => x.Key).ToHashSet();
                var keys = raw.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
                if (keys.Any(x => !options.Contains(x)))
                {
                    return (null, ComplianceOfficeRegistrationErrors.FieldUnknownOption);
                }

                return (keys.Count == 0 ? null : string.Join("|", keys), null);

            case FieldTypes.Date:
                // Date only: a time or an offset would move the day.
                if (DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
                        out var day))
                {
                    return (day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
                }

                return (null, ComplianceOfficeRegistrationErrors.FieldInvalidValue);

            default:
                return (raw, null);
        }
    }
}
