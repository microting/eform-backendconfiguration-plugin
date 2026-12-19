#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>What the server accepts in a control set: its name and its templates' "gælder for" and fallback rhythm.</summary>
[TestFixture]
public class ControlSetValidatorTests
{
    private static ControlSetTemplateModel Template(int id, ControlAppliesTo appliesTo = ControlAppliesTo.Property,
        int? fallbackType = null, int? fallbackEvery = null) => new()
    {
        ControlTemplateId = id, AppliesTo = appliesTo, FallbackRepeatType = fallbackType,
        FallbackRepeatEvery = fallbackEvery
    };

    [Test]
    public void Validate_AppliesToOutsideEnum_Refused()
    {
        Assert.That(ControlSetValidator.ValidateTemplates([Template(1, (ControlAppliesTo)4)]),
            Is.EqualTo(new[] { ComplianceControlSetErrors.AppliesToInvalid }));
        Assert.That(ControlSetValidator.ValidateTemplates([Template(1, (ControlAppliesTo)(-1))]),
            Is.EqualTo(new[] { ComplianceControlSetErrors.AppliesToInvalid }));
        // Control: every value of the enum is accepted.
        Assert.That(ControlSetValidator.ValidateTemplates([
            Template(1), Template(1, ControlAppliesTo.EachStable), Template(1, ControlAppliesTo.EachRoom),
            Template(1, ControlAppliesTo.EachOutdoor)
        ]), Is.Empty);
    }

    [TestCase(2, 5, TestName = "Validate_FallbackNotInList_Refused(Week 5)")]
    [TestCase(3, 2, TestName = "Validate_FallbackNotInList_Refused(Month 2)")]
    [TestCase(4, 2, TestName = "Validate_FallbackNotInList_Refused(Year 2)")]
    [TestCase(1, 1, TestName = "Validate_FallbackNotInList_Refused(Day 1)")]
    [TestCase(3, null, TestName = "Validate_FallbackNotInList_Refused(Month without every)")]
    [TestCase(null, 1, TestName = "Validate_FallbackNotInList_Refused(every without type)")]
    public void Validate_FallbackNotInList_Refused(int? type, int? every) =>
        Assert.That(ControlSetValidator.ValidateTemplates([Template(1, fallbackType: type, fallbackEvery: every)]),
            Is.EqualTo(new[] { ComplianceControlSetErrors.FallbackInvalid }));

    [Test]
    public void Validate_FallbackInList_Accepted()
    {
        var offered = new (int, int)[] { (2, 1), (2, 2), (2, 3), (2, 4), (3, 1), (3, 3), (3, 6), (4, 1) };
        foreach (var (type, every) in offered)
        {
            Assert.That(ControlSetValidator.ValidateTemplates([Template(1, fallbackType: type, fallbackEvery: every)]),
                Is.Empty, $"{type}/{every}");
        }

        Assert.That(ControlSetValidator.ValidateTemplates([Template(1)]), Is.Empty, "no fallback");
    }

    [Test]
    public void Validate_DuplicateTemplateAndAppliesTo_Refused()
    {
        Assert.That(ControlSetValidator.ValidateTemplates([Template(7), Template(7)]),
            Is.EqualTo(new[] { ComplianceControlSetErrors.TemplateTwice }));
        // Control: the same template for another kind of place is another control.
        Assert.That(ControlSetValidator.ValidateTemplates([Template(7), Template(7, ControlAppliesTo.EachStable)]),
            Is.Empty);
    }

    [Test]
    public void Validate_NameRequiredMax250()
    {
        Assert.Multiple(() =>
        {
            foreach (var name in new[] { null, "", "   ", new string('a', 251) })
            {
                Assert.That(ControlSetValidator.ValidateTexts(new ControlSetCreateModel { Name = name }),
                    Is.EqualTo(new[] { ComplianceControlSetErrors.SetNameInvalid }), name ?? "null");
            }

            Assert.That(ControlSetValidator.ValidateTexts(new ControlSetCreateModel { Name = new string('a', 250) }),
                Is.Empty);
            Assert.That(ControlSetValidator.ValidateTexts(new ControlSetCreateModel { Name = "  Egne  " }), Is.Empty,
                "trimmed");
            Assert.That(ControlSetValidator.ValidateTexts(
                    new ControlSetCreateModel { Name = "Egne", Description = new string('b', 1001) }),
                Is.EqualTo(new[] { ComplianceControlSetErrors.SetDescriptionTooLong }));
        });
    }

    [Test]
    public void EveryErrorKey_HasADanishTextInEveryLanguage()
    {
        var keys = typeof(ComplianceControlSetErrors).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(x => (string)x.GetRawConstantValue()!).ToList();
        var entries = Entries();
        var locales = entries["BackendConfiguration"].Keys.ToList();
        Assert.Multiple(() =>
        {
            foreach (var key in keys)
            {
                Assert.That(entries.ContainsKey(key), Is.True, key);
                if (!entries.ContainsKey(key)) continue;
                Assert.That(entries[key].Keys, Is.EquivalentTo(locales), key);
                Assert.That(entries[key]["da"], Is.Not.Empty.And.Not.EqualTo(key), key);
            }

            Assert.That(entries.GetValueOrDefault(ComplianceControlSetErrors.TemplateInUse)?["da"],
                Is.EqualTo("Skabelonen bruges i et kontrolsæt"));
            Assert.That(entries.GetValueOrDefault(ComplianceControlSetErrors.SetInRollout)?["da"],
                Is.EqualTo("Sættet bruges i en udrulning"));
            Assert.That(entries.GetValueOrDefault(ComplianceControlSetErrors.TemplateHasLiveLink)?["da"],
                Is.EqualTo("Skabelonen er i brug: gem som kladde"));
        });
    }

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
