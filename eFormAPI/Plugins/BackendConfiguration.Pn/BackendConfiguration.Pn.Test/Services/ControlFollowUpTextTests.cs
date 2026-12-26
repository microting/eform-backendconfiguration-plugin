using System;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>The texts of a rule's follow-up and reminder, and the follow-up's deadline.</summary>
[TestFixture]
public class ControlFollowUpTextTests
{
    [Test]
    public void ControlFollowUpText_TitleShortened_DescriptionAndDeadline()
    {
        Assert.That(ControlFollowUpText.Title("Køleskab", "Temperatur"), Is.EqualTo("Køleskab – Temperatur"));
        var longControl = new string('K', 300);
        var title = ControlFollowUpText.Title(longControl, "Temperatur");
        Assert.That(title, Has.Length.EqualTo(AdhocFollowUp.TitleMaxLength));
        Assert.That(title, Does.EndWith("… – Temperatur"), "the control's part is shortened, the field kept");

        Assert.That(ControlFollowUpText.Description("Temperatur", "9,5 °C", "Regelgården", new DateOnly(2027, 1, 4)),
            Is.EqualTo("Temperatur: 9,5 °C · Regelgården · runde 04.01.2027"));
        Assert.That(ControlFollowUpText.Deadline(new DateOnly(2027, 1, 30), 3), Is.EqualTo(new DateOnly(2027, 2, 2)));

        Assert.That(ControlFollowUpText.SourceRef(new ControlRuleHit { ComplianceId = 12, FieldId = 34, FieldRuleId = 56 }),
            Is.EqualTo("ctl:12:34:56"));

        Assert.That(ControlFollowUpText.ReminderTitle("Køleskab"), Is.EqualTo("Påmindelse: Køleskab"));
        Assert.That(ControlFollowUpText.ReminderTitle(new string('K', 300)), Has.Length.EqualTo(200));
        Assert.That(ControlFollowUpText.ReminderBody("Utæt", "Regelgården"), Is.EqualTo("Utæt · Regelgården"));
        Assert.That(ControlFollowUpText.ReminderBody(new string('U', 500), "Regelgården"), Has.Length.EqualTo(400));
    }
}
