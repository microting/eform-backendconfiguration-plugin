#nullable enable
using System;
using System.Globalization;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.TaskReminders;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>The texts and the deadline of a rule's follow-up and reminder.</summary>
internal static class ControlFollowUpText
{
    internal const string ReminderTitlePrefix = "Påmindelse: ";

    /// <summary>The follow-up's reference: one per round, field and rule (4a's office deviations use rule 0).</summary>
    internal static string SourceRef(ControlRuleHit hit) =>
        string.Create(CultureInfo.InvariantCulture, $"ctl:{hit.ComplianceId}:{hit.FieldId}:{hit.FieldRuleId}");

    /// <summary>
    /// A logbook entry's follow-up reference (L3): one per entry, field and rule. The control reference would be
    /// <c>ctl:0:…</c> for every entry, and the Adhoc create answers the first task for a repeated reference.
    /// </summary>
    internal static string EntrySourceRef(ControlRuleHit hit) =>
        string.Create(CultureInfo.InvariantCulture, $"lbk:{hit.LogbookEntryId}:{hit.FieldId}:{hit.FieldRuleId}");

    /// <summary>"&lt;kontrol&gt; – &lt;felt&gt;", as 4a's office follow-ups are titled.</summary>
    internal static string Title(string control, string field) =>
        ComplianceOfficeRegistrationService.FollowUpTitle(control, field);

    /// <summary>"&lt;felt&gt;: &lt;svar&gt; · &lt;ejendom&gt; · runde &lt;dd.MM.yyyy&gt;".</summary>
    internal static string Description(string field, string? answer, string property, DateOnly round) =>
        string.Create(CultureInfo.InvariantCulture, $"{field}: {answer} · {property} · runde {round:dd.MM.yyyy}");

    /// <summary>The answer date plus the rule's days.</summary>
    internal static DateOnly Deadline(DateOnly answerDate, int days) => answerDate.AddDays(days);

    /// <summary>"Påmindelse: &lt;kontrol&gt;", at most the outbox's title width.</summary>
    internal static string ReminderTitle(string control) =>
        TaskReminderText.Fit(ReminderTitlePrefix + control, TaskReminderText.TitleMax);

    /// <summary>"&lt;felt&gt; · &lt;ejendom&gt;", at most the outbox's body width.</summary>
    internal static string ReminderBody(string field, string property) =>
        TaskReminderText.Fit($"{field} · {property}", TaskReminderText.BodyMax);

    /// <summary>C1: the rule's own task text, trimmed, or null for today's title.</summary>
    internal static string? OwnTitle(RuleActionValue value) =>
        string.IsNullOrWhiteSpace(value.Text) ? null : value.Text.Trim();

    /// <summary>C1: the description with the round's comment as a second line, when there is one.</summary>
    internal static string WithComment(string description, string? comment) =>
        string.IsNullOrWhiteSpace(comment) ? description : $"{description}\nKommentar: {comment.Trim()}";
}
