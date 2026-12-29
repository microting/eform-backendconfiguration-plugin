#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Every locked template this release ships (the embedded Resources/ComplianceTemplates files): only the eight
/// field types, unique keys, a field's type never changing under its key, and frequency and rules the editor's
/// validator accepts.
/// </summary>
[TestFixture]
public class LockedTemplateDefinitionTests
{
    private static IReadOnlyList<LockedTemplateDefinition> Shipped() => new EmbeddedLockedTemplateSource().Load();

    private static IEnumerable<(LockedTemplateDefinition Template, LockedFieldDefinition Field)> ShippedFields() =>
        Shipped().SelectMany(t => t.Fields.Select(f => (t, f)));

    [Test]
    public void TheShippedFiles_AreFound()
    {
        Assert.That(Shipped().Select(x => x.Key), Does.Contain("vandsystem"));
    }

    [Test]
    public void EveryShippedTemplate_UsesOnlyTheEightTypes()
    {
        foreach (var (template, field) in ShippedFields())
        {
            Assert.That(ComplianceTemplateValidator.OfferedFieldTypes, Does.Contain(field.FieldType),
                $"{template.Key}/{field.Key}");
        }
    }

    [Test]
    public void EveryShippedTemplate_HasUniqueTemplateFieldAndOptionKeys()
    {
        var templates = Shipped();
        Assert.That(templates.Select(x => x.Key), Is.Unique, "template keys");
        Assert.That(templates.SelectMany(x => x.FolderPath).GroupBy(x => x.Key)
            .Where(g => g.Select(f => f.Name).Distinct().Count() > 1).Select(g => g.Key), Is.Empty,
            "a folder key names one folder");
        foreach (var template in templates)
        {
            Assert.That(template.Key, Is.Not.Empty);
            Assert.That(template.Version, Is.GreaterThan(0), template.Key);
            Assert.That(template.Fields.Select(x => x.Key), Is.Unique, $"{template.Key}: field keys");
            foreach (var field in template.Fields)
            {
                Assert.That(field.Key, Is.Not.Empty, template.Key);
                Assert.That(field.Options.Select(x => x.Key), Is.Unique, $"{template.Key}/{field.Key}: option keys");
            }
        }
    }

    [Test]
    public void EveryShippedField_KeepsItsTypeAgainstRecordedList()
    {
        var recorded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(
            Path.Combine(TestContext.CurrentContext.TestDirectory, "TestData", "LockedTemplateFieldTypes.json")))!;
        foreach (var (template, field) in ShippedFields())
        {
            var key = $"{template.Key}/{field.Key}";
            Assert.That(recorded.ContainsKey(key), Is.True,
                $"{key} is not in TestData/LockedTemplateFieldTypes.json: record each new field key with its type");
            Assert.That(field.FieldType, Is.EqualTo(recorded[key]),
                $"{key} changed type: a different question needs a new key");
        }
    }

    [Test]
    public void EveryShippedField_FrequencyAndRulesPassTheValidator()
    {
        foreach (var template in Shipped())
        {
            Assert.That(ComplianceTemplateValidator.ValidateName(template.Da.Name), Is.Empty, template.Key);
            foreach (var field in template.Fields)
            {
                var model = new ComplianceFieldModel
                {
                    FieldKey = field.Key,
                    FieldType = field.FieldType,
                    Required = field.Required,
                    Texts = [new ComplianceFieldTextModel { LanguageId = 1, Label = field.Da.Label }],
                    Options = field.Options.Select(o => new ComplianceOptionModel
                    {
                        Key = o.Key, Texts = [new ComplianceOptionTextModel { LanguageId = 1, Text = o.Da }]
                    }).ToList(),
                    UnitName = field.UnitName,
                    MinValue = field.MinValue,
                    MaxValue = field.MaxValue,
                    DecimalCount = field.DecimalCount,
                    FrequencyUnit = field.FrequencyUnit,
                    FrequencyEvery = field.FrequencyEvery,
                    Rules = field.Rules.ToList()
                };
                Assert.That(ComplianceTemplateValidator.ValidateField(model), Is.Empty, $"{template.Key}/{field.Key}");
                Assert.That(field.Da.Label, Is.Not.Empty, $"{template.Key}/{field.Key}: Danish label");
            }
        }
    }

    [Test]
    public void Vandsystem_IsShippedAsSpecified()
    {
        var water = Shipped().Single(x => x.Key == "vandsystem");
        Assert.Multiple(() =>
        {
            Assert.That(water.Version, Is.EqualTo(2));
            Assert.That(water.Type, Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That(water.Da.Name, Is.EqualTo("Vandsystem"));
            Assert.That(water.FolderPath, Is.EqualTo(new[]
            {
                new LockedFolderRef("miljoetilsyn", "Miljøtilsyn", 0), new LockedFolderRef("kontrolplan", "Kontrolplan", 0),
                new LockedFolderRef("kp-foder-og-vand", "Foder og vand", 1)
            }));
            Assert.That(water.Fields.Select(x => (x.Key, x.FieldType, x.Da.Label)), Is.EqualTo(new[]
            {
                ("drikkenipler", "CheckBox", "Drikkenipler virker"), ("vandmaaler", "Number", "Vandmåler aflæst"),
                ("utaetheder", "CheckBox", "Ingen utætheder")
            }));
        });
        var meter = water.Fields[1];
        Assert.Multiple(() =>
        {
            Assert.That((meter.UnitName, meter.MinValue, meter.MaxValue), Is.EqualTo(("m³", "0", "300")));
            Assert.That((meter.FrequencyUnit, meter.FrequencyEvery),
                Is.EqualTo(((FieldFrequencyUnit?)FieldFrequencyUnit.Month, (int?)1)), "Hver måned");
            Assert.That(meter.Rules.Select(x => (x.Condition, x.Action, x.ActionValue)), Is.EqualTo(new[]
            {
                (FieldRuleCondition.AboveMax, FieldRuleAction.RequireComment, (string?)null),
                (FieldRuleCondition.AboveMax, FieldRuleAction.CreateFollowUp, "3")
            }));
            Assert.That(water.Fields.Where(x => x.Key != "vandmaaler").Select(x => x.FrequencyUnit), Is.All.Null, "Altid");
        });
    }
}
