#nullable enable
using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Roadmap L3: what a logbook entry's create does with a key it has seen before, the logbook's etag, and the limit
/// operators (conditions 6-9) a rule may not use yet.
/// </summary>
[TestFixture]
public class LogbookEntryStepsTests
{
    private const int Site = 7;
    private const int Property = 11;
    private const int Template = 13;

    private static LogbookEntry Entry(LogbookEntryState state = LogbookEntryState.Open, int caseId = 0) => new()
    {
        ClientKey = "k", SdkSiteId = Site, PropertyId = Property, ControlTemplateId = Template, State = state,
        MicrotingSdkCaseId = caseId
    };

    [Test]
    public void Decide_NoEntry_New() =>
        Assert.That(LogbookEntrySteps.Decide(null, Site, Property, Template, false),
            Is.EqualTo(LogbookCreateDecision.New));

    [TestCase(Site + 1, Property, Template)]
    [TestCase(Site, Property + 1, Template)]
    [TestCase(Site, Property, Template + 1)]
    public void Decide_AnotherWorkerPropertyOrLogbook_KeyInUse(int site, int property, int template) =>
        Assert.That(LogbookEntrySteps.Decide(Entry(LogbookEntryState.Submitted, 5), site, property, template, true),
            Is.EqualTo(LogbookCreateDecision.KeyInUse));

    [Test]
    public void Decide_SubmittedOrCreateRecorded_Replay()
    {
        Assert.That(LogbookEntrySteps.Decide(Entry(LogbookEntryState.Submitted, 5), Site, Property, Template, false),
            Is.EqualTo(LogbookCreateDecision.Replay));
        Assert.That(LogbookEntrySteps.Decide(Entry(caseId: 5), Site, Property, Template, true),
            Is.EqualTo(LogbookCreateDecision.Replay));
    }

    [Test]
    public void Decide_OpenAndNotRecorded_Resume()
    {
        Assert.That(LogbookEntrySteps.Decide(Entry(), Site, Property, Template, false),
            Is.EqualTo(LogbookCreateDecision.Resume));
        Assert.That(LogbookEntrySteps.Decide(Entry(caseId: 5), Site, Property, Template, false),
            Is.EqualTo(LogbookCreateDecision.Resume));
    }

    [Test]
    public void Etag_StableAndChangesWithEveryPart()
    {
        var at = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        var etag = LogbookEntrySteps.Etag(Template, 2, at, "r1");
        Assert.That(etag, Has.Length.EqualTo(16));
        Assert.That(LogbookEntrySteps.Etag(Template, 2, at, "r1"), Is.EqualTo(etag));
        var others = new HashSet<string>
        {
            LogbookEntrySteps.Etag(Template + 1, 2, at, "r1"),
            LogbookEntrySteps.Etag(Template, 3, at, "r1"),
            LogbookEntrySteps.Etag(Template, 2, at.AddSeconds(1), "r1"),
            LogbookEntrySteps.Etag(Template, 2, at, "r2")
        };
        Assert.That(others, Has.Count.EqualTo(4).And.No.Member(etag));
    }

    [TestCase(FieldRuleCondition.LessThan)]
    [TestCase(FieldRuleCondition.LessOrEqual)]
    [TestCase(FieldRuleCondition.GreaterThan)]
    [TestCase(FieldRuleCondition.GreaterOrEqual)]
    public void ValidateField_LimitOperators_RuleInvalid(FieldRuleCondition condition)
    {
        var field = new ComplianceFieldModel
        {
            FieldType = "Number",
            Texts = [new ComplianceFieldTextModel { LanguageId = 1, Label = "Fælder" }],
            MaxValue = "8",
            Rules = [new ComplianceFieldRuleModel { Condition = condition, ConditionValue = "5",
                Action = FieldRuleAction.RequirePhoto }]
        };
        Assert.That(ComplianceTemplateValidator.ValidateField(field),
            Does.Contain(ComplianceTemplateErrors.RuleInvalid));
    }
}
