#nullable enable
using System.Globalization;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Services.ComplianceTemplates;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// The ActionValue of a CreateFollowUp / SendReminder rule: "7" (today's format, still valid) or
/// "7;g=12;u=1;c=1;t=Ret utæthed" - days 1..365, optional ";g=&lt;worker tag id&gt;", optional ";u=1", optional ";c=1"
/// (C1: the follow-up carries the round's photos and comment), optional ";t=&lt;own task text&gt;" (C1: the rest of
/// the value), in this order only. Digits are read as today's validator reads days (int.TryParse, NumberStyles.None,
/// invariant): "007" is 7, "7;g=012" is group 12. Whether the text is valid is the validator's
/// (<see cref="IsValidText"/>); parsing only splits it off.
/// </summary>
public readonly partial record struct RuleActionValue(int Days, int? WorkerTagId, bool Urgent,
    bool CarriesEvidence = false, string? Text = null)
{
    private const int MaxLength = 255;

    /// <summary>The longest own task text (C1), after trim.</summary>
    public const int MaxTextLength = 200;

    [GeneratedRegex(@"^([0-9]+)(;g=([0-9]+))?(;u=1)?(;c=1)?(;t=(.*))?\z",
        RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Pattern();

    public static bool TryParse(string? value, out RuleActionValue result)
    {
        result = default;
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
        {
            return false;
        }

        var match = Pattern().Match(value);
        if (!match.Success
            || !TryParseDigits(match.Groups[1].Value, out var days)
            || days is < ComplianceTemplateValidator.MinDays or > ComplianceTemplateValidator.MaxDays)
        {
            return false;
        }

        int? group = null;
        if (match.Groups[3].Success)
        {
            if (!TryParseDigits(match.Groups[3].Value, out var g) || g <= 0)
            {
                return false;
            }

            group = g;
        }

        result = new RuleActionValue(days, group, match.Groups[4].Success, match.Groups[5].Success,
            match.Groups[7].Success ? match.Groups[7].Value : null);
        return true;
    }

    /// <summary>Whether the value carries a C1 option (evidence or an own text).</summary>
    public bool HasFollowUpExtras => CarriesEvidence || Text != null;

    /// <summary>An own task text: 1..<see cref="MaxTextLength"/> characters after trim, no line break or control character.</summary>
    public static bool IsValidText(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxTextLength)
        {
            return false;
        }

        foreach (var c in trimmed)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Digits as today's validator reads days.</summary>
    private static bool TryParseDigits(string digits, out int value) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>"7" when there is no option, so a rule saved without options is stored as today.</summary>
    public string Format() =>
        string.Create(CultureInfo.InvariantCulture,
            $"{Days}{(WorkerTagId is { } g ? $";g={g}" : "")}{(Urgent ? ";u=1" : "")}{(CarriesEvidence ? ";c=1" : "")}{(Text is { } t ? $";t={t}" : "")}");
}
