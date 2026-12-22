using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlRuleEvaluatorTests
{
    private static readonly RuleEvidence NoEvidence = new(false, false);

    private static RuleSpec Rule(int id, FieldRuleCondition c, string? cv, FieldRuleAction a, string? av = null) =>
        new(id, c, cv, a, av);

    private static RuleField Field(int id, string type, decimal? min, decimal? max, params RuleSpec[] rules) =>
        new(id, type, min, max, rules);

    private static IReadOnlyList<FiredRule> Run(RuleField field, string? answer, RuleEvidence? ev = null, bool hasRow = true)
    {
        var answers = new Dictionary<int, string?>();
        if (hasRow) answers[field.FieldId] = answer;
        return ControlRuleEvaluator.Evaluate([field], answers, ev ?? NoEvidence);
    }

    private static int[] Ids(IReadOnlyList<FiredRule> fired) => fired.Select(x => x.RuleId).ToArray();

    private static RuleField SingleSelect() => Field(1, Constants.FieldTypes.SingleSelect, null, null,
        Rule(10, FieldRuleCondition.Equals, "2", FieldRuleAction.CreateFollowUp, "7"),
        Rule(11, FieldRuleCondition.NotEquals, "2", FieldRuleAction.SendReminder, "3"));

    [TestCase("2", new[] { 10 })]
    [TestCase("3", new[] { 11 })]
    public void Evaluate_SingleSelect_EqualsAndNotEquals_OnOptionKey(string answer, int[] expected)
    {
        Assert.That(Ids(Run(SingleSelect(), answer)), Is.EqualTo(expected));
    }

    [Test]
    public void Evaluate_SingleSelect_FiredRuleCarriesItsFields()
    {
        var fired = Run(SingleSelect(), "2").Single();
        Assert.That(fired.FieldId, Is.EqualTo(1));
        Assert.That(fired.Action, Is.EqualTo(FieldRuleAction.CreateFollowUp));
        Assert.That(fired.ActionValue, Is.EqualTo("7"));
        Assert.That(fired.EvidenceMissing, Is.False);
    }

    [TestCase("a|b|c", new[] { 10 })]
    [TestCase("a|c", new[] { 11 })]
    [TestCase("bb", new[] { 11 })]
    public void Evaluate_MultiSelect_EqualsMeansContains(string answer, int[] expected)
    {
        var f = Field(1, Constants.FieldTypes.MultiSelect, null, null,
            Rule(10, FieldRuleCondition.Equals, "b", FieldRuleAction.CreateFollowUp, "7"),
            Rule(11, FieldRuleCondition.NotEquals, "b", FieldRuleAction.SendReminder, "3"));
        Assert.That(Ids(Run(f, answer)), Is.EqualTo(expected));
    }

    [TestCase("checked", true, new[] { 10 })]
    [TestCase("unchecked", true, new[] { 11 })]
    [TestCase(null, false, new[] { 11 })]
    [TestCase(null, true, new[] { 11 })]
    [TestCase("", true, new[] { 11 })]
    public void Evaluate_CheckBox_MissingValueIsUnchecked(string? answer, bool hasRow, int[] expected)
    {
        var f = Field(1, Constants.FieldTypes.CheckBox, null, null,
            Rule(10, FieldRuleCondition.Equals, "checked", FieldRuleAction.CreateFollowUp, "7"),
            Rule(11, FieldRuleCondition.Equals, "unchecked", FieldRuleAction.SendReminder, "3"));
        Assert.That(Ids(Run(f, answer, hasRow: hasRow)), Is.EqualTo(expected));
    }

    [TestCase("2,5", new[] { 1, 3 })]
    [TestCase("2.5", new[] { 1, 3 })]
    [TestCase("10,5", new[] { 2, 3 })]
    [TestCase("3", new int[0])]
    [TestCase("10", new int[0])]
    [TestCase("-1", new[] { 1, 3 })]
    [TestCase("+5", new int[0])]
    public void Evaluate_Number_BelowAboveOutside_CommaOrPoint(string answer, int[] expected)
    {
        var f = Field(1, Constants.FieldTypes.Number, 3m, 10m,
            Rule(1, FieldRuleCondition.BelowMin, null, FieldRuleAction.CreateFollowUp, "1"),
            Rule(2, FieldRuleCondition.AboveMax, null, FieldRuleAction.CreateFollowUp, "1"),
            Rule(3, FieldRuleCondition.OutsideLimits, null, FieldRuleAction.CreateFollowUp, "1"));
        Assert.That(Ids(Run(f, answer)), Is.EqualTo(expected));
    }

    [TestCase(3, null, "2", 1)]
    [TestCase(3, null, "1000", 0)]
    [TestCase(null, 10, "11", 1)]
    [TestCase(null, 10, "-1000", 0)]
    public void Evaluate_OutsideLimits_UsesWhicheverLimitIsSet(int? min, int? max, string answer, int fired)
    {
        var f = Field(1, Constants.FieldTypes.Number, min, max,
            Rule(3, FieldRuleCondition.OutsideLimits, null, FieldRuleAction.CreateFollowUp, "1"));
        Assert.That(Run(f, answer), Has.Count.EqualTo(fired));
    }

    [TestCase(Constants.FieldTypes.SingleSelect, FieldRuleCondition.NotEquals, "2", null, false)]
    [TestCase(Constants.FieldTypes.SingleSelect, FieldRuleCondition.NotEquals, "2", null, true)]
    [TestCase(Constants.FieldTypes.SingleSelect, FieldRuleCondition.NotEquals, "2", "", true)]
    [TestCase(Constants.FieldTypes.MultiSelect, FieldRuleCondition.NotEquals, "2", null, false)]
    [TestCase(Constants.FieldTypes.Number, FieldRuleCondition.OutsideLimits, null, null, false)]
    [TestCase(Constants.FieldTypes.Number, FieldRuleCondition.OutsideLimits, null, "", true)]
    public void Evaluate_Unanswered_FiresNothing_NotEqualsIncluded(string type, FieldRuleCondition condition,
        string? conditionValue, string? answer, bool hasRow)
    {
        var f = Field(1, type, 3m, 5m, Rule(1, condition, conditionValue, FieldRuleAction.CreateFollowUp, "1"));
        Assert.That(Run(f, answer, hasRow: hasRow), Is.Empty);
    }

    [TestCase("abc")]
    [TestCase("1,2,3")]
    [TestCase(" ")]
    public void Evaluate_NumberNotParsable_FiresNothing(string answer)
    {
        var f = Field(1, Constants.FieldTypes.Number, 3m, 5m,
            Rule(1, FieldRuleCondition.OutsideLimits, null, FieldRuleAction.CreateFollowUp, "1"),
            Rule(2, FieldRuleCondition.BelowMin, null, FieldRuleAction.CreateFollowUp, "1"));
        Assert.That(Run(f, answer), Is.Empty);
    }

    [TestCase("2,5", true, 2.5)]
    [TestCase("-2.5", true, -2.5)]
    [TestCase(null, false, 0)]
    [TestCase("1e3", false, 0)]
    public void TryParseNumber_CommaPointSign(string? text, bool ok, double expected)
    {
        Assert.That(ControlRuleEvaluator.TryParseNumber(text, out var value), Is.EqualTo(ok));
        if (ok) Assert.That(value, Is.EqualTo((decimal)expected));
    }

    [TestCase(false, false, new[] { true, true, true, false, false })]
    [TestCase(true, false, new[] { false, true, true, false, false })]
    [TestCase(false, true, new[] { true, false, false, false, false })]
    [TestCase(true, true, new[] { false, false, false, false, false })]
    public void Evaluate_RequirePhotoAndComment_EvidenceMissing(bool photo, bool comment, bool[] expected)
    {
        var f = Field(1, Constants.FieldTypes.CheckBox, null, null,
            Rule(1, FieldRuleCondition.Equals, "checked", FieldRuleAction.RequirePhoto),
            Rule(2, FieldRuleCondition.Equals, "checked", FieldRuleAction.RequireComment),
            Rule(3, FieldRuleCondition.Equals, "checked", FieldRuleAction.RequireComment),
            Rule(4, FieldRuleCondition.Equals, "checked", FieldRuleAction.CreateFollowUp, "2"),
            Rule(5, FieldRuleCondition.Equals, "checked", FieldRuleAction.SendReminder, "2"));
        var fired = Run(f, "checked", new RuleEvidence(photo, comment));
        Assert.That(fired, Has.Count.EqualTo(5));
        Assert.That(fired.Select(x => x.EvidenceMissing).ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public void Evaluate_RuleThatDoesNotMatch_NotReturned()
    {
        var f = Field(1, Constants.FieldTypes.CheckBox, null, null,
            Rule(1, FieldRuleCondition.Equals, "checked", FieldRuleAction.RequirePhoto));
        Assert.That(Run(f, "unchecked"), Is.Empty);
    }
}
