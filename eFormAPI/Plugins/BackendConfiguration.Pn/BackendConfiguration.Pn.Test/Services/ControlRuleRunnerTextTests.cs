using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ControlRules;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>A hit's <c>Text</c>: the answer as a person reads it.</summary>
[TestFixture]
public class ControlRuleRunnerTextTests
{
    private static readonly IReadOnlyDictionary<(int FieldId, string Key), string> Options =
        new Dictionary<(int, string), string> { [(1, "1")] = "Ren", [(1, "2")] = "Snavset", [(2, "1")] = "Andet felt" };

    private static ControlFieldFacts Field(int id, string type, string? unit = null) =>
        new(id, type, false, unit, null, null, null, [], []);

    private static string Text(ControlFieldFacts field, string? answer) =>
        ControlRuleRunner.AnswerText(field, answer, Options);

    [Test]
    public void AnswerText_SingleSelect_DanishOptionText() =>
        Assert.That(Text(Field(1, Constants.FieldTypes.SingleSelect), "2"), Is.EqualTo("Snavset"));

    [Test]
    public void AnswerText_MultiSelect_TextsJoined_KeyWithoutTextStaysKey() =>
        Assert.That(Text(Field(1, Constants.FieldTypes.MultiSelect), "2|1|7"), Is.EqualTo("Snavset, Ren, 7"));

    [TestCase("checked", "Ja")]
    [TestCase("unchecked", "Nej")]
    [TestCase(null, "Nej")]
    public void AnswerText_CheckBox_JaNej(string? answer, string expected) =>
        Assert.That(Text(Field(3, Constants.FieldTypes.CheckBox), answer), Is.EqualTo(expected));

    [Test]
    public void AnswerText_Number_WithUnit() =>
        Assert.That(Text(Field(4, Constants.FieldTypes.Number, "°C"), "9,5"), Is.EqualTo("9,5 °C"));

    [Test]
    public void AnswerText_Number_WithoutUnit() =>
        Assert.That(Text(Field(4, Constants.FieldTypes.Number), "9,5"), Is.EqualTo("9,5"));

    [Test]
    public void AnswerText_AtMostTheColumnWidth()
    {
        var text = Text(Field(4, Constants.FieldTypes.Number, "°C"), new string('9', 1200));
        Assert.That(text, Has.Length.EqualTo(ControlRuleRunner.TextLength));
        Assert.That(ControlRuleRunner.TextLength, Is.EqualTo(1000));
    }
}
