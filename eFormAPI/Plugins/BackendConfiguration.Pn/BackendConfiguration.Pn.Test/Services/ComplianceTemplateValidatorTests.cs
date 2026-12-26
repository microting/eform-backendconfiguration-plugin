#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>What the server accepts in a compliance template's field: type, frequency, limits and conditions.</summary>
[TestFixture]
public class ComplianceTemplateValidatorTests
{
    private const int Danish = 1;

    private static ComplianceFieldModel Field(string type, params ComplianceFieldRuleModel[] rules) => new()
    {
        FieldType = type,
        Texts = [new ComplianceFieldTextModel { LanguageId = Danish, Label = "Felt" }],
        Rules = rules.ToList()
    };

    private static ComplianceFieldModel Select(params string[] keys)
    {
        var field = Field(Constants.FieldTypes.SingleSelect);
        field.Options = keys.Select(k => new ComplianceOptionModel
        {
            Key = k, Texts = [new ComplianceOptionTextModel { LanguageId = Danish, Text = k }]
        }).ToList();
        return field;
    }

    private static ComplianceFieldModel Number(string? min, string? max, params ComplianceFieldRuleModel[] rules)
    {
        var field = Field(Constants.FieldTypes.Number, rules);
        field.MinValue = min;
        field.MaxValue = max;
        return field;
    }

    private static ComplianceFieldRuleModel Rule(FieldRuleCondition condition, string? conditionValue = null,
        FieldRuleAction action = FieldRuleAction.RequireComment, string? actionValue = null) => new()
    {
        Condition = condition, ConditionValue = conditionValue, Action = action, ActionValue = actionValue
    };

    private static IReadOnlyList<string> Errors(ComplianceFieldModel field) =>
        ComplianceTemplateValidator.ValidateField(field);

    [TestCase(Constants.FieldTypes.FieldGroup)]
    public void Validate_RefusesFieldType(string type)
    {
        Assert.That(Errors(Field(type)), Is.EqualTo(new[] { ComplianceTemplateErrors.FieldTypeNotOffered }));
    }

    [Test]
    public void Validate_AcceptsEveryOneOfTheElevenTypes()
    {
        var eleven = new[]
        {
            Constants.FieldTypes.Text, Constants.FieldTypes.Number, Constants.FieldTypes.CheckBox,
            Constants.FieldTypes.SingleSelect, Constants.FieldTypes.MultiSelect, Constants.FieldTypes.Date,
            Constants.FieldTypes.Comment, Constants.FieldTypes.Picture, Constants.FieldTypes.Signature,
            Constants.FieldTypes.ShowPdf, Constants.FieldTypes.None
        };

        Assert.That(ComplianceTemplateValidator.OfferedFieldTypes, Is.EquivalentTo(eleven));
        foreach (var type in eleven)
        {
            Assert.That(Errors(Field(type)), Is.Empty, type);
        }
    }

    [Test]
    public void Validate_Frequency_AcceptsOnlyTheListedValues()
    {
        var listed = new (FieldFrequencyUnit?, int?)[]
        {
            (null, null), (FieldFrequencyUnit.Week, 1), (FieldFrequencyUnit.Week, 2), (FieldFrequencyUnit.Week, 3),
            (FieldFrequencyUnit.Week, 4), (FieldFrequencyUnit.Month, 1), (FieldFrequencyUnit.Month, 3),
            (FieldFrequencyUnit.Month, 6), (FieldFrequencyUnit.Month, 12), (FieldFrequencyUnit.Never, null)
        };
        Assert.That(ComplianceFrequencyOptions.All, Is.EqualTo(listed), "the ten values, in the editor's order");

        // "Andet …" (F2, decided 2026-12-26): every 1-52 weeks and 1-24 months are accepted too.
        foreach (var (unit, every) in listed.Append((FieldFrequencyUnit.Week, 5)).Append((FieldFrequencyUnit.Month, 2)))
        {
            var field = Field(Constants.FieldTypes.Text);
            field.FrequencyUnit = unit;
            field.FrequencyEvery = every;
            Assert.That(Errors(field), Is.Empty, $"{unit} {every}");
        }

        foreach (var (unit, every) in new (FieldFrequencyUnit?, int?)[]
                 {
                     (FieldFrequencyUnit.Never, 3),
                     (FieldFrequencyUnit.Week, null), (null, 1), ((FieldFrequencyUnit)9, 1)
                 })
        {
            var field = Field(Constants.FieldTypes.Text);
            field.FrequencyUnit = unit;
            field.FrequencyEvery = every;
            Assert.That(Errors(field), Is.EqualTo(new[] { ComplianceTemplateErrors.FrequencyNotOffered }),
                $"{unit} {every}");
        }
    }

    [TestCase(1, true)]
    [TestCase(2, true)]
    [TestCase(30, true)]
    [TestCase(365, true)]
    [TestCase(0, false)]
    [TestCase(-1, false)]
    [TestCase(366, false)]
    [TestCase(null, false)]
    public void Validate_FrequencyEveryNDays_WithinBounds(int? every, bool accepted)
    {
        var field = Field(Constants.FieldTypes.Text);
        field.FrequencyUnit = FieldFrequencyUnit.Day;
        field.FrequencyEvery = every;

        Assert.That(Errors(field),
            accepted ? Is.Empty : Is.EqualTo(new[] { ComplianceTemplateErrors.FrequencyNotOffered }));
    }

    [TestCase(FieldFrequencyUnit.Week, 5, true)]
    [TestCase(FieldFrequencyUnit.Week, 52, true)]
    [TestCase(FieldFrequencyUnit.Week, 53, false)]
    [TestCase(FieldFrequencyUnit.Week, 0, false)]
    [TestCase(FieldFrequencyUnit.Month, 2, true)]
    [TestCase(FieldFrequencyUnit.Month, 24, true)]
    [TestCase(FieldFrequencyUnit.Month, 25, false)]
    [TestCase(FieldFrequencyUnit.Month, 0, false)]
    public void Validate_FrequencyEveryNWeeksOrMonths_WithinBounds(FieldFrequencyUnit unit, int every, bool accepted)
    {
        var field = Field(Constants.FieldTypes.Text);
        field.FrequencyUnit = unit;
        field.FrequencyEvery = every;

        Assert.That(Errors(field),
            accepted ? Is.Empty : Is.EqualTo(new[] { ComplianceTemplateErrors.FrequencyNotOffered }));
    }

    [Test]
    public void Validate_EqualsOnNumber_Refused()
    {
        Assert.That(Errors(Number("0", "10", Rule(FieldRuleCondition.Equals, "1"))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleConditionNotForFieldType }));
        Assert.That(Errors(Number("0", "10", Rule(FieldRuleCondition.NotEquals, "1"))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleConditionNotForFieldType }));
    }

    [Test]
    public void Validate_AboveMaxOnText_Refused()
    {
        Assert.That(Errors(Field(Constants.FieldTypes.Text, Rule(FieldRuleCondition.AboveMax))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleConditionNotForFieldType }));
        Assert.That(Errors(Field(Constants.FieldTypes.CheckBox, Rule(FieldRuleCondition.OutsideLimits))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleConditionNotForFieldType }));
    }

    [Test]
    public void Validate_AboveMaxWithoutMax_Refused()
    {
        Assert.That(Errors(Number("0", null, Rule(FieldRuleCondition.AboveMax))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleLimitMissing }));
        Assert.That(Errors(Number(null, "300", Rule(FieldRuleCondition.BelowMin))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleLimitMissing }));
        Assert.That(Errors(Number(null, null, Rule(FieldRuleCondition.OutsideLimits))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleLimitMissing }));

        Assert.That(Errors(Number("0", "300", Rule(FieldRuleCondition.AboveMax), Rule(FieldRuleCondition.BelowMin),
            Rule(FieldRuleCondition.OutsideLimits))), Is.Empty, "with both limits every limit condition is accepted");
    }

    [Test]
    public void Validate_EqualsWithUnknownOptionKey_Refused()
    {
        var select = Select("1", "2");
        select.Rules = [Rule(FieldRuleCondition.Equals, "3")];
        Assert.That(Errors(select), Is.EqualTo(new[] { ComplianceTemplateErrors.RuleUnknownOption }));

        select.Rules = [Rule(FieldRuleCondition.NotEquals, "2")];
        Assert.That(Errors(select), Is.Empty);

        Assert.That(Errors(Field(Constants.FieldTypes.CheckBox, Rule(FieldRuleCondition.Equals, "checked"),
            Rule(FieldRuleCondition.NotEquals, "unchecked"))), Is.Empty);
        Assert.That(Errors(Field(Constants.FieldTypes.CheckBox, Rule(FieldRuleCondition.Equals, "1"))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleUnknownOption }));
    }

    [TestCase("0", false)]
    [TestCase("1", true)]
    [TestCase("365", true)]
    [TestCase("366", false)]
    [TestCase("", false)]
    [TestCase("3,5", false)]
    public void Validate_FollowUpDays(string days, bool accepted)
    {
        foreach (var action in new[] { FieldRuleAction.CreateFollowUp, FieldRuleAction.SendReminder })
        {
            var errors = Errors(Number("0", "300", Rule(FieldRuleCondition.AboveMax, null, action, days)));
            Assert.That(errors,
                accepted ? Is.Empty : Is.EqualTo(new[] { ComplianceTemplateErrors.RuleDaysOutOfRange }),
                $"{action} {days}");
        }
    }

    [Test]
    public void Validate_PhotoAndCommentActions_TakeNoValue()
    {
        Assert.That(Errors(Number("0", "300", Rule(FieldRuleCondition.AboveMax, null, FieldRuleAction.RequirePhoto, "3"))),
            Is.EqualTo(new[] { ComplianceTemplateErrors.RuleValueNotAllowed }));
        Assert.That(Errors(Number("0", "300", Rule(FieldRuleCondition.AboveMax, null, FieldRuleAction.RequirePhoto))),
            Is.Empty);
    }

    [Test]
    public void Save_DanishDecimalComma_StoredInvariant()
    {
        var field = Number("2,5", "300,25");

        Assert.That(Errors(field), Is.Empty, "a decimal comma is accepted");
        Assert.That(ComplianceTemplateValidator.NormalizeLimit(field.MinValue), Is.EqualTo("2.5"));
        Assert.That(ComplianceTemplateValidator.NormalizeLimit(field.MaxValue), Is.EqualTo("300.25"));
        Assert.That(ComplianceTemplateValidator.NormalizeLimit(" "), Is.Null, "empty is no limit");
        Assert.That(Errors(Number("1.000,5", null)), Is.EqualTo(new[] { ComplianceTemplateErrors.LimitNotANumber }),
            "thousands separators are not a number");
        Assert.That(Errors(Number("abc", null)), Is.EqualTo(new[] { ComplianceTemplateErrors.LimitNotANumber }));
    }

    [Test]
    public void Save_MinAboveMax_Refused()
    {
        Assert.That(Errors(Number("300", "2,5")), Is.EqualTo(new[] { ComplianceTemplateErrors.MinAboveMax }));
        Assert.That(Errors(Number("2,5", "2.5")), Is.Empty, "equal limits are accepted");
        Assert.That(DanishText(ComplianceTemplateErrors.MinAboveMax), Is.EqualTo("Min må ikke være større end maks"));
    }

    [TestCase(null, false)]
    [TestCase("   ", false)]
    [TestCase("Vandsystem", true)]
    public void Validate_DanishNameRequired(string? name, bool accepted)
    {
        var model = new ComplianceTemplateModel
        {
            Texts = [new ComplianceTextModel { LanguageId = Danish, Name = name }, new ComplianceTextModel { LanguageId = 2, Name = "Water" }]
        };

        Assert.That(ComplianceTemplateValidator.Validate(model, Danish),
            accepted ? Is.Empty : Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateNameInvalid }));
    }

    [Test]
    public void Validate_NameOfMoreThan250Characters_Refused()
    {
        Assert.That(ComplianceTemplateValidator.ValidateName(new string('æ', 250)), Is.Empty);
        Assert.That(ComplianceTemplateValidator.ValidateName(new string('æ', 251)),
            Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateNameInvalid }));
    }

    /// <summary>Every refusal has a text in every shipped locale, and the Danish one is not the key.</summary>
    [Test]
    public void EveryErrorKey_HasADanishText()
    {
        var keys = typeof(ComplianceTemplateErrors).GetFields()
            .Select(f => (string)f.GetRawConstantValue()!).ToList();
        var entries = Entries();
        var locales = entries["BackendConfiguration"].Keys.ToList();

        foreach (var key in keys)
        {
            Assert.That(entries.ContainsKey(key), Is.True, key);
            Assert.That(entries[key].Keys, Is.EquivalentTo(locales), key);
            Assert.That(entries[key]["da"], Is.Not.Empty.And.Not.EqualTo(key), key);
        }
    }

    private static string DanishText(string key) => Entries()[key]["da"];

    private static Dictionary<string, Dictionary<string, string>> Entries()
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        using var stream = assembly.GetManifestResourceStream($"{assembly.GetName().Name}.Resources.localization.json")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        return json.RootElement.EnumerateArray().ToDictionary(
            e => e.GetProperty("Key").GetString()!,
            e => e.GetProperty("LocalizedValue").EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.GetString() ?? ""));
    }
}
