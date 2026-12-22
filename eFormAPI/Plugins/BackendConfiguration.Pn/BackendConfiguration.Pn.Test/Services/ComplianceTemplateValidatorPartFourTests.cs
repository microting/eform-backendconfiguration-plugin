#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Part 4b's template rules: Signature, ShowPdf (SOP) and info text ("None") are offered, a follow-up rule may name a
/// group and be urgent, and a locked template's "urgent" is folded into the rule's action value.
/// </summary>
[TestFixture]
public class ComplianceTemplateValidatorPartFourTests
{
    private const int Danish = 1;

    private static ComplianceFieldModel Field(string type, bool required = false,
        params ComplianceFieldRuleModel[] rules) => new()
    {
        FieldType = type,
        Required = required,
        Texts = [new ComplianceFieldTextModel { LanguageId = Danish, Label = "Felt" }],
        Rules = rules.ToList()
    };

    private static ComplianceFieldModel CheckBox(FieldRuleAction action, string? actionValue) =>
        Field(Constants.FieldTypes.CheckBox, false, new ComplianceFieldRuleModel
        {
            Condition = FieldRuleCondition.Equals, ConditionValue = ComplianceTemplateValidator.CheckBoxChecked,
            Action = action, ActionValue = actionValue
        });

    [TestCase(Constants.FieldTypes.Signature)]
    [TestCase(Constants.FieldTypes.ShowPdf)]
    [TestCase(Constants.FieldTypes.None)]
    public void Validate_AcceptsSignatureShowPdfNone(string type)
    {
        Assert.That(ComplianceTemplateValidator.OfferedFieldTypes, Does.Contain(type));
        Assert.That(ComplianceTemplateValidator.ValidateField(Field(type)), Is.Empty);
        Assert.That(ComplianceTemplateValidator.OfferedFieldTypes, Does.Not.Contain(Constants.FieldTypes.FieldGroup));
    }

    [Test]
    public void Validate_SignatureMayBeRequired_NoneAndShowPdfMayNot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ComplianceTemplateValidator.ValidateField(Field(Constants.FieldTypes.Signature, true)),
                Is.Empty);
            foreach (var type in new[] { Constants.FieldTypes.ShowPdf, Constants.FieldTypes.None })
            {
                Assert.That(ComplianceTemplateValidator.ValidateField(Field(type, true)),
                    Is.EqualTo(new[] { ComplianceTemplateErrors.FieldNotAnswerable }), type);
            }

            // None of the three takes a rule.
            foreach (var type in new[]
                     {
                         Constants.FieldTypes.Signature, Constants.FieldTypes.ShowPdf, Constants.FieldTypes.None
                     })
            {
                foreach (var condition in new[] { FieldRuleCondition.Equals, FieldRuleCondition.BelowMin })
                {
                    var rule = new ComplianceFieldRuleModel
                    {
                        Condition = condition,
                        ConditionValue = condition == FieldRuleCondition.Equals ? "1" : null,
                        Action = FieldRuleAction.RequireComment
                    };
                    Assert.That(ComplianceTemplateValidator.ValidateField(Field(type, false, rule)),
                        Does.Contain(ComplianceTemplateErrors.RuleConditionNotForFieldType), $"{type} {condition}");
                }
            }
        });
    }

    [TestCase(FieldRuleAction.CreateFollowUp, "7", null)]
    [TestCase(FieldRuleAction.CreateFollowUp, "7;g=12;u=1", null)]
    [TestCase(FieldRuleAction.CreateFollowUp, "7;g=12", null)]
    [TestCase(FieldRuleAction.CreateFollowUp, "3;u=1", null)]
    [TestCase(FieldRuleAction.SendReminder, "7", null)]
    [TestCase(FieldRuleAction.SendReminder, "7;g=12", ComplianceTemplateErrors.RuleOptionsOnlyForFollowUp)]
    [TestCase(FieldRuleAction.SendReminder, "7;u=1", ComplianceTemplateErrors.RuleOptionsOnlyForFollowUp)]
    [TestCase(FieldRuleAction.CreateFollowUp, "0;g=12", ComplianceTemplateErrors.RuleDaysOutOfRange)]
    [TestCase(FieldRuleAction.CreateFollowUp, "366", ComplianceTemplateErrors.RuleDaysOutOfRange)]
    [TestCase(FieldRuleAction.CreateFollowUp, "7;u=1;g=12", ComplianceTemplateErrors.RuleDaysOutOfRange)]
    [TestCase(FieldRuleAction.SendReminder, "7;x=1", ComplianceTemplateErrors.RuleDaysOutOfRange)]
    [TestCase(FieldRuleAction.RequirePhoto, "7;g=12", ComplianceTemplateErrors.RuleValueNotAllowed)]
    public void Validate_FollowUpOptions(FieldRuleAction action, string actionValue, string? error)
    {
        var errors = ComplianceTemplateValidator.ValidateField(CheckBox(action, actionValue));
        Assert.That(errors, error == null ? Is.Empty : Is.EqualTo(new[] { error }));
    }

    [Test]
    public void FollowUpGroupIds_AreTheGroupsOfFollowUpRules()
    {
        var model = new ComplianceTemplateModel
        {
            Fields =
            [
                CheckBox(FieldRuleAction.CreateFollowUp, "7;g=12;u=1"), CheckBox(FieldRuleAction.CreateFollowUp, "7"),
                CheckBox(FieldRuleAction.CreateFollowUp, "2;g=4"), CheckBox(FieldRuleAction.SendReminder, "7")
            ]
        };
        Assert.That(ComplianceTemplateValidator.FollowUpGroupIds(model), Is.EquivalentTo(new[] { 12, 4 }));
    }

    private static LockedTemplateDefinition Load(string rules)
    {
        var json = $$"""
            {
              "key": "inline", "version": 1, "type": "ScheduledControl",
              "da": { "name": "Inline" },
              "fields": [
                { "key": "f1", "fieldType": "CheckBox", "required": false, "da": { "label": "Felt" },
                  "rules": {{rules}} }
              ]
            }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return EmbeddedLockedTemplateSource.Normalize(EmbeddedLockedTemplateSource.Parse(stream, "inline"));
    }

    [Test]
    public void LockedUrgent_FoldedIntoActionValue()
    {
        var definition = Load("""
            [
              { "condition": "Equals", "conditionValue": "checked", "action": "CreateFollowUp", "actionValue": "7", "urgent": true },
              { "condition": "Equals", "conditionValue": "checked", "action": "CreateFollowUp", "actionValue": "3", "urgent": false },
              { "condition": "Equals", "conditionValue": "checked", "action": "SendReminder", "actionValue": "5" }
            ]
            """);
        var rules = definition.Fields.Single().Rules;
        Assert.That(rules.Select(x => (x.Action, x.ActionValue, x.Urgent)), Is.EqualTo(new[]
        {
            (FieldRuleAction.CreateFollowUp, (string?)"7;u=1", (bool?)null),
            (FieldRuleAction.CreateFollowUp, "3", null),
            (FieldRuleAction.SendReminder, "5", null)
        }));
        Assert.That(System.Text.Json.JsonSerializer.Serialize(rules[0]), Does.Not.Contain("Urgent"),
            "a folded rule is written without urgent");

        Assert.Throws<InvalidOperationException>(() => Load("""
            [ { "condition": "Equals", "conditionValue": "checked", "action": "SendReminder", "actionValue": "5", "urgent": true } ]
            """), "urgent on anything but a follow-up fails the load");
    }

    [TestCase("7;g=12", false)]
    [TestCase("7;g=12", true)]
    [TestCase("7;g=12;u=1", false)]
    public void LockedRuleNamingAGroup_FailsTheLoad(string actionValue, bool urgent)
    {
        var rule = $$"""
            [ { "condition": "Equals", "conditionValue": "checked", "action": "CreateFollowUp",
                "actionValue": "{{actionValue}}", "urgent": {{(urgent ? "true" : "false")}} } ]
            """;
        var refusal = Assert.Throws<InvalidOperationException>(() => Load(rule));
        Assert.That(refusal!.Message, Does.Contain("names no group"));
    }
}
