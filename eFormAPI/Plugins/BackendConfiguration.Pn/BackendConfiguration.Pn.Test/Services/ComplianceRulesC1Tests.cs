#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.SdkCases;
using Microsoft.AspNetCore.Http;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>C1 (rules 4c): limit operators, the own task text, the client handshake and free photos.</summary>
[TestFixture]
public class ComplianceRulesC1Tests
{
    private static ComplianceFieldModel NumberField(params ComplianceFieldRuleModel[] rules) => new()
    {
        FieldType = FieldTypes.Number,
        Texts = [new ComplianceFieldTextModel { LanguageId = 1, Label = "Temperatur" }],
        Rules = [.. rules]
    };

    private static ComplianceFieldRuleModel Rule(FieldRuleCondition c, string? cv, FieldRuleAction a,
        string? av = null) => new() { Condition = c, ConditionValue = cv, Action = a, ActionValue = av };

    // ------------------------------------------------------------------ validator

    [TestCase(FieldRuleCondition.LessThan, "5")]
    [TestCase(FieldRuleCondition.LessOrEqual, "-2,5")]
    [TestCase(FieldRuleCondition.GreaterThan, "25.5")]
    [TestCase(FieldRuleCondition.GreaterOrEqual, " 0 ")]
    public void Validate_LimitOperator_OnNumber_WithoutMinMax_Accepted(FieldRuleCondition condition, string value)
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(
            NumberField(Rule(condition, value, FieldRuleAction.RequirePhoto))), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("fem")]
    [TestCase("1e3")]
    public void Validate_LimitOperator_ValueNotANumber_Refused(string? value)
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(
                NumberField(Rule(FieldRuleCondition.GreaterThan, value, FieldRuleAction.RequireComment))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleLimitNotANumber }));
    }

    [TestCase(FieldTypes.Text)]
    [TestCase(FieldTypes.CheckBox)]
    public void Validate_LimitOperator_OnOtherType_Refused(string type)
    {
        var field = NumberField(Rule(FieldRuleCondition.LessThan, "5", FieldRuleAction.RequirePhoto));
        field.FieldType = type;
        Assert.That(ComplianceTemplateValidator.ValidateField(field),
            Does.Contain(ComplianceTemplateErrors.RuleConditionNotForFieldType));
    }

    [Test]
    public void Validate_FollowUpWithTextAndEvidence_Accepted()
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(NumberField(Rule(FieldRuleCondition.GreaterThan, "25",
            FieldRuleAction.CreateFollowUp, "7;g=12;u=1;c=1;t=For høj temperatur; tjek ventil"))), Is.Empty);
    }

    [TestCase("7;t=")]
    [TestCase("7;t=   ")]
    [TestCase("7;t=linje\nto")]
    public void Validate_FollowUpText_Invalid_Refused(string actionValue)
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(NumberField(Rule(FieldRuleCondition.GreaterThan, "25",
                FieldRuleAction.CreateFollowUp, actionValue))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleTextInvalid }));
    }

    [Test]
    public void Validate_FollowUpText_TooLong_Refused()
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(NumberField(Rule(FieldRuleCondition.GreaterThan, "25",
                FieldRuleAction.CreateFollowUp, "7;t=" + new string('x', RuleActionValue.MaxTextLength + 1)))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleTextInvalid }));
    }

    [TestCase("3;c=1")]
    [TestCase("3;t=Ring")]
    public void Validate_ReminderWithFollowUpOptions_Refused(string actionValue)
    {
        Assert.That(ComplianceTemplateValidator.ValidateField(NumberField(Rule(FieldRuleCondition.GreaterThan, "25",
                FieldRuleAction.SendReminder, actionValue))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleOptionsOnlyForFollowUp }));
    }

    // ------------------------------------------------------------------ action value

    [Test]
    public void ActionValue_FullGrammar_RoundTrips()
    {
        Assert.That(RuleActionValue.TryParse("7;g=12;u=1;c=1;t=Ret ;t=x", out var value), Is.True);
        Assert.That(value, Is.EqualTo(new RuleActionValue(7, 12, true, true, "Ret ;t=x")));
        Assert.That(value.Format(), Is.EqualTo("7;g=12;u=1;c=1;t=Ret ;t=x"));
    }

    [TestCase("7")]
    [TestCase("7;g=12;u=1")]
    [TestCase("3;u=1")]
    public void ActionValue_FourBValue_HasNoC1Option_FormatsAsStored(string stored)
    {
        Assert.That(RuleActionValue.TryParse(stored, out var value), Is.True);
        Assert.That(value.CarriesEvidence, Is.False);
        Assert.That(value.Text, Is.Null);
        Assert.That(value.Format(), Is.EqualTo(stored));
    }

    [TestCase("7;c=1;u=1")]
    [TestCase("7;t=x;c=1;g=2")]
    [TestCase("7;c=2")]
    public void ActionValue_OptionsOutOfOrder_NotParsedAsC1(string stored)
    {
        // ";t=" takes the rest of the value, so "7;t=x;c=1;g=2" is text "x;c=1;g=2": no evidence flag, no group.
        if (RuleActionValue.TryParse(stored, out var value))
        {
            Assert.That(value.CarriesEvidence, Is.False);
            Assert.That(value.WorkerTagId, Is.Null);
        }
    }

    // ------------------------------------------------------------------ evaluator

    [TestCase(FieldRuleCondition.LessThan, "4.9", true)]
    [TestCase(FieldRuleCondition.LessThan, "5", false)]
    [TestCase(FieldRuleCondition.LessOrEqual, "5", true)]
    [TestCase(FieldRuleCondition.LessOrEqual, "5,1", false)]
    [TestCase(FieldRuleCondition.GreaterThan, "5,1", true)]
    [TestCase(FieldRuleCondition.GreaterThan, "5", false)]
    [TestCase(FieldRuleCondition.GreaterOrEqual, "5", true)]
    [TestCase(FieldRuleCondition.GreaterOrEqual, "4.99", false)]
    public void Evaluate_LimitOperator_ComparesWithTheRulesLimit(FieldRuleCondition condition, string answer,
        bool fires)
    {
        var field = new RuleField(1, FieldTypes.Number, null, null,
            [new RuleSpec(10, condition, "5", FieldRuleAction.RequireComment, null)]);
        var fired = ControlRuleEvaluator.Evaluate([field], new Dictionary<int, string?> { [1] = answer },
            new RuleEvidence(false, false));
        Assert.That(fired.Count, Is.EqualTo(fires ? 1 : 0));
        if (fires) Assert.That(fired[0].EvidenceMissing, Is.True);
    }

    [Test]
    public void Evaluate_SeveralLimits_EachFiresOnItsOwn()
    {
        var field = new RuleField(1, FieldTypes.Number, null, null,
        [
            new RuleSpec(10, FieldRuleCondition.LessThan, "5", FieldRuleAction.RequireComment, null),
            new RuleSpec(11, FieldRuleCondition.GreaterThan, "25", FieldRuleAction.RequirePhoto, null),
            new RuleSpec(12, FieldRuleCondition.GreaterThan, "25", FieldRuleAction.CreateFollowUp, "7;c=1")
        ]);
        var fired = ControlRuleEvaluator.Evaluate([field], new Dictionary<int, string?> { [1] = "30" },
            new RuleEvidence(true, false));
        Assert.That(fired.Select(x => x.RuleId), Is.EqualTo(new[] { 11, 12 }));
        Assert.That(fired[0].EvidenceMissing, Is.False);
    }

    // ------------------------------------------------------------------ wire

    private static ControlFieldFacts Facts(params RuleSpec[] rules) =>
        new(1, FieldTypes.Number, false, "°C", null, null, null, rules, []);

    private static FormField Field() => new() { Id = 1, Label = "Temperatur", FieldType = FieldTypes.Number };

    private static readonly RuleSpec[] C1Rules =
    [
        new(10, FieldRuleCondition.GreaterThan, "25.50", FieldRuleAction.CreateFollowUp, "7;g=12;u=1;c=1;t=Ret ventil"),
        new(11, FieldRuleCondition.LessThan, "5", FieldRuleAction.SendReminder, "3"),
        new(12, FieldRuleCondition.Equals, null, FieldRuleAction.RequirePhoto, null),
        new(13, FieldRuleCondition.AboveMax, null, FieldRuleAction.CreateFollowUp, "7")
    ];

    [Test]
    public void Wire_OldApp_NoLimitOperatorAndNoFollowUpDetails()
    {
        var field = Field();
        ControlFieldWire.Apply(field, Facts(C1Rules));
        Assert.That(field.Rules.Select(x => x.Id), Is.EqualTo(new[] { 13 }));
        var rule = field.Rules.Single();
        Assert.That(rule.HasFollowUpTitle || rule.HasUrgent || rule.HasGroupName || rule.HasDays, Is.False);
    }

    [Test]
    public void Wire_AnnouncingApp_LimitOperatorsAndFollowUpDetails()
    {
        var field = Field();
        ControlFieldWire.Apply(field, Facts(C1Rules), new ClientRulesWire(new Dictionary<int, string> { [12] = "Teknik" }));
        Assert.That(field.Rules.Select(x => $"{x.Id}:{x.Condition}:{x.ConditionValue}"),
            Is.EqualTo(new[] { "10:8:25.50", "11:6:5", "13:4:" }));
        var followUp = field.Rules[0];
        Assert.That(followUp.FollowUpTitle, Is.EqualTo("Ret ventil"));
        Assert.That(followUp.Urgent, Is.True);
        Assert.That(followUp.GroupName, Is.EqualTo("Teknik"));
        Assert.That(followUp.Days, Is.EqualTo(7));
        var reminder = field.Rules[1];
        Assert.That(reminder.Days, Is.EqualTo(3));
        Assert.That(reminder.HasFollowUpTitle, Is.False);
        var old = field.Rules[2];
        Assert.That(old.FollowUpTitle, Is.EqualTo("Temperatur"), "no own text: the field's label");
        Assert.That(old.GroupName, Is.EqualTo(""), "no group: til fordeling");
    }

    [Test]
    public void Wire_AnnouncingApp_LimitThatIsNoNumber_LeftOut()
    {
        var field = Field();
        ControlFieldWire.Apply(field,
            Facts(new RuleSpec(10, FieldRuleCondition.GreaterThan, "x", FieldRuleAction.RequirePhoto, null)),
            ClientRulesWire.NoGroups);
        Assert.That(field.Rules, Is.Empty);
    }

    // ------------------------------------------------------------------ handshake

    [TestCase("field_rules_2", true)]
    [TestCase("logbooks, field_rules_2", true)]
    [TestCase("field_rules", false)]
    [TestCase("FIELD_RULES_2", false)]
    [TestCase("", false)]
    public void ClientRules_Announces_ReadsTheHeaderTokens(string header, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[ClientRules.Header] = header;
        Assert.That(ClientRules.Announces(context), Is.EqualTo(expected));
    }

    [Test]
    public void ClientRules_NoRequestOrNoHeader_DoesNotAnnounce()
    {
        Assert.That(ClientRules.Announces(null), Is.False);
        Assert.That(ClientRules.Announces(new DefaultHttpContext()), Is.False);
    }

    // ------------------------------------------------------------------ free photos

    [Test]
    public void FreePhotoIds_OnlyFreeEntries_InSlotOrder()
    {
        var envelope = new SdkCaseEnvelope
        {
            EventPhotos =
            [
                new SdkCasePhotoBody { Slot = 3, UploadedDataId = 30, Free = true },
                new SdkCasePhotoBody { Slot = 1, UploadedDataId = 10 },
                new SdkCasePhotoBody { Slot = 2, UploadedDataId = 20, Free = true }
            ]
        };
        Assert.That(ControlCaseEvidence.FreePhotoIds(SdkCaseEnvelopes.SerializeOrEmpty(envelope)),
            Is.EqualTo(new[] { 20, 30 }));
        Assert.That(ControlCaseEvidence.FreePhotoIds(null), Is.Empty);
    }

    [Test]
    public void Envelope_PhotoThatIsNotFree_SerializesWithoutTheKey()
    {
        var envelope = new SdkCaseEnvelope { EventPhotos = [new SdkCasePhotoBody { Slot = 1, UploadedDataId = 10 }] };
        Assert.That(SdkCaseEnvelopes.SerializeOrEmpty(envelope), Does.Not.Contain("free"));
    }

    [Test]
    public void FollowUpText_OwnTitleAndComment()
    {
        Assert.That(ControlFollowUpText.OwnTitle(new RuleActionValue(7, null, false, true, "  Ret  ")),
            Is.EqualTo("Ret"));
        Assert.That(ControlFollowUpText.OwnTitle(new RuleActionValue(7, null, false)), Is.Null);
        Assert.That(ControlFollowUpText.WithComment("a", " lille utæthed "), Is.EqualTo("a\nKommentar: lille utæthed"));
        Assert.That(ControlFollowUpText.WithComment("a", "  "), Is.EqualTo("a"));
    }
}
