#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlFieldWireTests
{
    private static ControlFieldFacts Facts(int id, string type, bool mandatory = false, string? unit = null,
        string? min = null, string? max = null, int? decimals = null, RuleSpec[]? rules = null,
        string[]? optionKeys = null) =>
        new(id, type, mandatory, unit, min, max, decimals, rules ?? [], optionKeys ?? []);

    private static FormField Field(int id, string type, bool required = false) => new()
    {
        Id = id, Label = "Felt", Description = "Hjælp", FieldType = type, Required = required, Value = "v"
    };

    private static string[] Wire(FormField field) =>
        field.Rules.Select(r => $"{r.Id}:{r.Condition}:{r.ConditionValue}:{r.Action}").ToArray();

    [Test]
    public void Apply_SelectConditionAsOptionIndex_CheckBoxAsOneZero_StaleKeyDropped()
    {
        // Keys in display order "3", "1", "2": key "1" is index 1. Key "9" is no longer an option.
        var select = Field(1, FieldTypes.SingleSelect);
        select.Options.AddRange(["C", "A", "B"]);
        ControlFieldWire.Apply(select, Facts(1, FieldTypes.SingleSelect, optionKeys: ["3", "1", "2"], rules:
        [
            new RuleSpec(10, FieldRuleCondition.Equals, "1", FieldRuleAction.RequireComment, null),
            new RuleSpec(11, FieldRuleCondition.NotEquals, "9", FieldRuleAction.RequirePhoto, null),
            new RuleSpec(12, FieldRuleCondition.Equals, "3", FieldRuleAction.CreateFollowUp, "7;g=12;u=1")
        ]));
        var multi = Field(2, FieldTypes.MultiSelect);
        ControlFieldWire.Apply(multi, Facts(2, FieldTypes.MultiSelect, optionKeys: ["1", "2"], rules:
            [new RuleSpec(20, FieldRuleCondition.Equals, "2", FieldRuleAction.SendReminder, "2")]));
        var checkBox = Field(3, FieldTypes.CheckBox);
        ControlFieldWire.Apply(checkBox, Facts(3, FieldTypes.CheckBox, rules:
        [
            new RuleSpec(30, FieldRuleCondition.Equals, ComplianceTemplateValidator.CheckBoxChecked,
                FieldRuleAction.RequirePhoto, null),
            new RuleSpec(31, FieldRuleCondition.NotEquals, ComplianceTemplateValidator.CheckBoxUnchecked,
                FieldRuleAction.RequireComment, null),
            new RuleSpec(32, FieldRuleCondition.Equals, "maybe", FieldRuleAction.RequireComment, null)
        ]));

        Assert.Multiple(() =>
        {
            Assert.That(Wire(select), Is.EqualTo(new[] { "10:1:1:2", "12:1:0:3" }));
            Assert.That(select.Options, Is.EqualTo(new[] { "C", "A", "B" }), "options are not touched");
            Assert.That(Wire(multi), Is.EqualTo(new[] { "20:1:1:4" }));
            Assert.That(Wire(checkBox), Is.EqualTo(new[] { "30:1:1:1", "31:2:0:2" }));
            foreach (var field in new[] { select, multi, checkBox })
            {
                Assert.That(field.HasControl && field.Control, Is.True);
                Assert.That(field.HasRulesRequired && !field.RulesRequired, Is.True);
                Assert.That(field.HasUnit || field.HasMinValue || field.HasMaxValue || field.HasDecimals, Is.False,
                    "no Number facts on a select or CheckBox");
            }
        });

        // Applying again gives the same field.
        var again = select.Clone();
        ControlFieldWire.Apply(again, Facts(1, FieldTypes.SingleSelect, optionKeys: ["3", "1", "2"], rules:
        [
            new RuleSpec(10, FieldRuleCondition.Equals, "1", FieldRuleAction.RequireComment, null),
            new RuleSpec(11, FieldRuleCondition.NotEquals, "9", FieldRuleAction.RequirePhoto, null),
            new RuleSpec(12, FieldRuleCondition.Equals, "3", FieldRuleAction.CreateFollowUp, "7;g=12;u=1")
        ]));
        Assert.That(again, Is.EqualTo(select));
    }

    [Test]
    public void Apply_SignatureRequired_SentNotRequired_RulesRequiredTrue()
    {
        var signature = Field(5, FieldTypes.Signature, required: true);
        ControlFieldWire.Apply(signature, Facts(5, FieldTypes.Signature, mandatory: true));
        var text = Field(6, FieldTypes.Text, required: true);
        ControlFieldWire.Apply(text, Facts(6, FieldTypes.Text, mandatory: true));

        Assert.Multiple(() =>
        {
            Assert.That(signature.Required, Is.False, "an older app can always finish");
            Assert.That(signature.RulesRequired, Is.True);
            Assert.That(signature.Control, Is.True);
            Assert.That(text.Required, Is.True, "only a Signature field is relaxed");
            Assert.That(text.RulesRequired, Is.True);
            Assert.That((signature.Id, signature.Label, signature.Description, signature.FieldType, signature.Value),
                Is.EqualTo((5, "Felt", "Hjælp", FieldTypes.Signature, "v")), "fields 1-7 but required untouched");
        });

        // Relax (switch off): only required, nothing else.
        var relaxed = Field(7, FieldTypes.Signature, required: true);
        ControlFieldWire.Relax(relaxed);
        var expected = Field(7, FieldTypes.Signature);
        Assert.That(relaxed, Is.EqualTo(expected));
        var otherRelaxed = Field(8, FieldTypes.Picture, required: true);
        ControlFieldWire.Relax(otherRelaxed);
        Assert.That(otherRelaxed, Is.EqualTo(Field(8, FieldTypes.Picture, required: true)));
    }

    [Test]
    public void Apply_NumberOnlyLimits_UnsetLimitsAbsent()
    {
        var full = Field(1, FieldTypes.Number, required: true);
        ControlFieldWire.Apply(full, Facts(1, FieldTypes.Number, mandatory: true, unit: "°C", min: "2.5", max: "8",
            decimals: 1, rules:
            [
                new RuleSpec(10, FieldRuleCondition.OutsideLimits, null, FieldRuleAction.CreateFollowUp, "3"),
                new RuleSpec(11, FieldRuleCondition.AboveMax, null, FieldRuleAction.RequirePhoto, null)
            ]));
        var bare = Field(2, FieldTypes.Number);
        ControlFieldWire.Apply(bare, Facts(2, FieldTypes.Number, unit: "", min: "2"));
        // Only a Number carries unit, limits and decimals on the wire, whatever its facts hold.
        var text = Field(3, FieldTypes.Text);
        ControlFieldWire.Apply(text, Facts(3, FieldTypes.Text, unit: "kg", min: "1", max: "2", decimals: 0));

        Assert.Multiple(() =>
        {
            Assert.That((full.Unit, full.MinValue, full.MaxValue, full.Decimals), Is.EqualTo(("°C", "2.5", "8", 1)));
            Assert.That(full.Required, Is.True);
            Assert.That(Wire(full), Is.EqualTo(new[] { "10:5::3", "11:4::1" }));
            Assert.That(bare.HasUnit, Is.False, "an empty unit is not set");
            Assert.That(bare.HasMinValue && bare.MinValue == "2", Is.True);
            Assert.That(bare.HasMaxValue, Is.False);
            Assert.That(bare.HasDecimals, Is.False);
            Assert.That(bare.Rules, Is.Empty);
            Assert.That(text.HasUnit || text.HasMinValue || text.HasMaxValue || text.HasDecimals, Is.False);
        });
    }
}
