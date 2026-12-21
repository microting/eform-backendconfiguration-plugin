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
}
