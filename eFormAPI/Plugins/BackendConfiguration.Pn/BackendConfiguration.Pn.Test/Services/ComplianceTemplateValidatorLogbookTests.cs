#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Roadmap L1: what fits a Logbook. It accepts every field type a scheduled control accepts, but no SendReminder rule,
/// and it has no frequency ("Vis feltet").
/// </summary>
[TestFixture]
public class ComplianceTemplateValidatorLogbookTests
{
    private const int Danish = 1;

    private static ComplianceFieldModel Field(string type, params FieldRuleAction[] actions) => new()
    {
        FieldType = type,
        Texts = [new ComplianceFieldTextModel { LanguageId = Danish, Label = "Felt" }],
        Rules = actions.Select(action => new ComplianceFieldRuleModel
        {
            Condition = FieldRuleCondition.Equals, ConditionValue = ComplianceTemplateValidator.CheckBoxUnchecked,
            Action = action, ActionValue = action is FieldRuleAction.CreateFollowUp or FieldRuleAction.SendReminder
                ? "7"
                : null
        }).ToList()
    };

    private static ComplianceTemplateModel Template(ControlTemplateType type, params ComplianceFieldModel[] fields) =>
        new()
        {
            Type = type,
            Texts = [new ComplianceTextModel { LanguageId = Danish, Name = "Skadedyr" }],
            Fields = fields.ToList()
        };

    private static readonly string[] OfferedTypes = ComplianceTemplateValidator.OfferedFieldTypes.ToArray();

    [TestCaseSource(nameof(OfferedTypes))]
    public void FitsType_Logbook_AcceptsEveryOfferedFieldType(string fieldType)
    {
        Assert.That(ComplianceTemplateValidator.FitsType(ControlTemplateType.Logbook, Field(fieldType)), Is.True);
    }

    [TestCase(FieldRuleAction.RequirePhoto)]
    [TestCase(FieldRuleAction.RequireComment)]
    [TestCase(FieldRuleAction.CreateFollowUp)]
    public void FitsType_Logbook_AcceptsEveryRuleButSendReminder(FieldRuleAction action)
    {
        Assert.That(ComplianceTemplateValidator.FitsType(ControlTemplateType.Logbook, Field("CheckBox", action)),
            Is.True);
    }

    [Test]
    public void FitsType_Logbook_RefusesSendReminder()
    {
        var field = Field("CheckBox", FieldRuleAction.CreateFollowUp, FieldRuleAction.SendReminder);

        Assert.Multiple(() =>
        {
            Assert.That(ComplianceTemplateValidator.FitsType(ControlTemplateType.Logbook, field), Is.False);
            Assert.That(ComplianceTemplateValidator.FitsType(ControlTemplateType.ScheduledControl, field), Is.True,
                "a scheduled control keeps its reminders");
        });
    }

    [Test]
    public void Validate_LogbookWithSendReminder_FieldsDoNotFit()
    {
        var errors = ComplianceTemplateValidator.Validate(
            Template(ControlTemplateType.Logbook, Field("Text"), Field("CheckBox", FieldRuleAction.SendReminder)),
            Danish);

        Assert.That(errors, Is.EqualTo(new[] { ComplianceTemplateErrors.FieldsDoNotFit }));
    }

    [Test]
    public void Validate_ScheduledControlWithSendReminder_Accepted()
    {
        var errors = ComplianceTemplateValidator.Validate(
            Template(ControlTemplateType.ScheduledControl, Field("CheckBox", FieldRuleAction.SendReminder)), Danish);

        Assert.That(errors, Is.Empty);
    }

    [Test]
    public void ClearFrequencies_EveryFieldAlwaysShown()
    {
        var monthly = Field("Number");
        monthly.FrequencyUnit = FieldFrequencyUnit.Month;
        monthly.FrequencyEvery = 1;
        var weekly = Field("Text");
        weekly.FrequencyUnit = FieldFrequencyUnit.Week;
        weekly.FrequencyEvery = 2;

        ComplianceTemplateValidator.ClearFrequencies([monthly, weekly]);

        Assert.That(new[] { monthly, weekly }.Select(x => (x.FrequencyUnit, x.FrequencyEvery)),
            Is.All.EqualTo(((FieldFrequencyUnit?)null, (int?)null)));
    }
}
