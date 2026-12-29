#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// S3: Microting's 16 Miljøtilsyn checklists from Skallen (plan 2026-12-29-compliance-s3-miljoetilsyn-content.md,
/// section 2) as this release ships them: keys, names, folders, field counts and types, rules, and the set v2.
/// </summary>
[TestFixture]
public class MiljoetilsynContentDefinitionTests
{
    private static IReadOnlyList<LockedTemplateDefinition> Shipped() => new EmbeddedLockedTemplateSource().Load();

    private static LockedSetDefinition Set() => new EmbeddedLockedSetSource().Load().Single(x => x.Key == "miljoetilsyn");

    private static readonly (string Key, string Name, string[] Folders)[] Expected =
    [
        ("fodersystem", "Fodersystem", ["miljoetilsyn", "kontrolplan", "kp-foder-og-vand"]),
        ("toerfodersystem", "Tørfodersystem", ["miljoetilsyn", "kontrolplan", "kp-foder-og-vand"]),
        ("vaadfodersystem", "Vådfodersystem", ["miljoetilsyn", "kontrolplan", "kp-foder-og-vand"]),
        ("vandsystem", "Vandsystem", ["miljoetilsyn", "kontrolplan", "kp-foder-og-vand"]),
        ("siloer-og-roerfoering", "Siloer og rørføring", ["miljoetilsyn", "kontrolplan", "kp-foder-og-vand"]),
        ("ventilationssystem", "Ventilationssystem", ["miljoetilsyn", "kontrolplan", "kp-stald-og-inventar"]),
        ("staldinventar", "Staldinventar", ["miljoetilsyn", "kontrolplan", "kp-stald-og-inventar"]),
        ("gyllepumper", "Gyllepumper", ["miljoetilsyn", "kontrolplan", "kp-stald-og-inventar"]),
        ("gyllebeholder-aaben", "Åben", ["miljoetilsyn", "gyllebeholdere"]),
        ("gyllebeholder-aaben-alarm", "Åben alarm", ["miljoetilsyn", "gyllebeholdere"]),
        ("gyllebeholder-lukket", "Lukket", ["miljoetilsyn", "gyllebeholdere"]),
        ("gyllebeholder-lukket-alarm", "Lukket alarm", ["miljoetilsyn", "gyllebeholdere"]),
        ("gylleudslusning", "Gylleudslusning", ["miljoetilsyn", "miljoeteknologi", "mt-gylleudslusning"]),
        ("gyllekoeling", "Gyllekøling", ["miljoetilsyn", "miljoeteknologi", "mt-gyllekoeling"]),
        ("forsuring", "Forsuring", ["miljoetilsyn", "miljoeteknologi", "mt-forsuring"]),
        ("luftrensning", "Luftrensning", ["miljoetilsyn", "miljoeteknologi", "mt-luftrensning"])
    ];

    /// <summary>Section 2.1: name, parent and sort order of each of the ten folders.</summary>
    private static readonly Dictionary<string, (string Name, string? Parent, int SortOrder)> Folders = new()
    {
        ["miljoetilsyn"] = ("Miljøtilsyn", null, 0),
        ["kontrolplan"] = ("Kontrolplan", "miljoetilsyn", 0),
        ["kp-foder-og-vand"] = ("Foder og vand", "kontrolplan", 1),
        ["kp-stald-og-inventar"] = ("Stald og inventar", "kontrolplan", 2),
        ["gyllebeholdere"] = ("Gyllebeholdere", "miljoetilsyn", 2),
        ["miljoeteknologi"] = ("Miljøteknologi", "miljoetilsyn", 3),
        ["mt-gylleudslusning"] = ("Gylleudslusning", "miljoeteknologi", 1),
        ["mt-gyllekoeling"] = ("Gyllekøling", "miljoeteknologi", 2),
        ["mt-forsuring"] = ("Forsuring", "miljoeteknologi", 3),
        ["mt-luftrensning"] = ("Luftrensning", "miljoeteknologi", 4)
    };

    [Test]
    public void TheSixteenChecklists_HaveTheirKeysNamesAndFolders()
    {
        var shipped = Shipped().ToDictionary(x => x.Key);
        Assert.That(shipped.Keys, Is.EquivalentTo(Expected.Select(x => x.Key)), "exactly the 16 checklists");
        Assert.Multiple(() =>
        {
            foreach (var (key, name, folders) in Expected)
            {
                var template = shipped[key];
                Assert.That(template.Da.Name, Is.EqualTo(name), key);
                Assert.That(template.Type, Is.EqualTo(ControlTemplateType.ScheduledControl), key);
                Assert.That(template.FolderPath.Select(x => x.Key), Is.EqualTo(folders), key);
            }
        });
    }

    [Test]
    public void EveryFolder_HasItsNameParentAndSortOrder_TheSameInEveryFile()
    {
        var refs = Shipped().SelectMany(t => t.FolderPath.Select((folder, i) =>
            (Folder: folder, Parent: i == 0 ? null : t.FolderPath[i - 1].Key))).ToList();
        Assert.That(refs.Select(x => x.Folder.Key).Distinct(), Is.EquivalentTo(Folders.Keys), "ten folders");
        Assert.Multiple(() =>
        {
            foreach (var (folder, parent) in refs)
            {
                Assert.That((folder.Name, parent, folder.SortOrder),
                    Is.EqualTo((Folders[folder.Key].Name, Folders[folder.Key].Parent, (int?)Folders[folder.Key].SortOrder)),
                    folder.Key);
            }
        });
    }

    [Test]
    public void FieldCounts_MatchThePlan()
    {
        var fields = Shipped().SelectMany(t => t.Fields).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(fields, Has.Count.EqualTo(61));
            Assert.That(fields.Count(x => x.FieldType == FieldTypes.CheckBox), Is.EqualTo(34));
            Assert.That(fields.Count(x => x.FieldType == FieldTypes.Number), Is.EqualTo(4));
            Assert.That(fields.Count(x => OptionKeys(x) == "ok,ikke-ok"), Is.EqualTo(15), "OK/Ikke OK");
            Assert.That(fields.Count(x => OptionKeys(x) == "ja,nej"), Is.EqualTo(8), "Ja/Nej");
            Assert.That(fields.Count(x => x.FieldType == FieldTypes.SingleSelect), Is.EqualTo(23), "no other select");
            Assert.That(fields.Count(x => x.FieldType == FieldTypes.ShowPdf), Is.Zero, "no SOP field (2.5)");
        });
    }

    [Test]
    public void Rules_AreTheEighteenOfThePlan_PlusVandsystemsTwo()
    {
        var rules = Shipped().ToDictionary(x => x.Key, x => x.Fields.SelectMany(f => f.Rules).ToList());
        Assert.Multiple(() =>
        {
            Assert.That(rules.Values.Sum(x => x.Count), Is.EqualTo(20));
            Assert.That(rules["vandsystem"], Has.Count.EqualTo(2));
            Assert.That(rules["fodersystem"], Has.Count.EqualTo(7));
            Assert.That(rules["toerfodersystem"], Has.Count.EqualTo(7));
            foreach (var tank in new[]
                         { "gyllebeholder-aaben", "gyllebeholder-aaben-alarm", "gyllebeholder-lukket", "gyllebeholder-lukket-alarm" })
            {
                Assert.That(rules[tank], Has.Count.EqualTo(1), tank);
            }
        });
    }

    [Test]
    public void FollowUps_NameNoGroup_HaveSevenDaysAndTheirText_AndSixAreUrgent()
    {
        // Vandsystem is the pilot, kept as it was shipped (its follow-up is the bare "3").
        var followUps = Shipped().Where(x => x.Key != "vandsystem")
            .SelectMany(t => t.Fields.SelectMany(f => f.Rules.Select(r => (Template: t.Key, Rule: r))))
            .Where(x => x.Rule.Action == FieldRuleAction.CreateFollowUp)
            .Select(x => (x.Template, Value: Parse(x.Rule.ActionValue)))
            .ToList();
        Assert.Multiple(() =>
        {
            Assert.That(followUps.Select(x => x.Value.WorkerTagId), Is.All.Null, "a locked template names no group");
            Assert.That(followUps.Select(x => x.Value.Days), Is.All.EqualTo(7));
            Assert.That(followUps.Select(x => x.Value.CarriesEvidence), Is.All.True, "the round's photo and comment");
            Assert.That(followUps.Select(x => x.Value.Urgent), Is.All.True, "every follow-up is urgent");
            Assert.That(followUps.Select(x => (x.Template, x.Value.Text)), Is.EquivalentTo(new[]
            {
                ("fodersystem", "Utæthed i fodersystem"), ("fodersystem", "For høj temperatur i foderkøkken"),
                ("toerfodersystem", "Utæthed i fodersystem"), ("toerfodersystem", "For høj temperatur i foderkøkken"),
                ("gyllebeholder-lukket", "Telt uden skader: Nej"), ("gyllebeholder-lukket-alarm", "Telt uden skader: Nej")
            }));
        });
    }

    [Test]
    public void EnglishTexts_AreNielssGlossaryOnly()
    {
        var shipped = Shipped();
        var names = shipped.Where(x => x.En != null).Select(x => (x.Da.Name, x.En!.Name));
        var labels = shipped.SelectMany(t => t.Fields).Where(x => x.En != null).Select(x => (x.Da.Label, x.En!.Label))
            .Distinct();
        Assert.Multiple(() =>
        {
            Assert.That(names, Is.EquivalentTo(new[] { ("Staldinventar", "Pen equipment"), ("Gyllekøling", "Slurry cooling") }));
            Assert.That(labels, Is.EquivalentTo(new[]
            {
                ("Er fodersystemet tæt?", "Is the feeding system leak-proof"),
                ("Drikkenipler virker", "Drinking nipples are working"),
                ("Spjæld bevæger sig frit", "Dampers move freely")
            }));
        });
    }

    [Test]
    public void TheSet_HasTheSixteenRowsOfThePlan()
    {
        var set = Set();
        Assert.Multiple(() =>
        {
            Assert.That(set.Version, Is.EqualTo(2));
            Assert.That(set.Templates.OrderBy(x => x.SortOrder).Select(x => (x.TemplateKey, x.AppliesTo, x.SortOrder)),
                Is.EqualTo(new[]
                {
                    ("fodersystem", ControlAppliesTo.Property, 1), ("toerfodersystem", ControlAppliesTo.Property, 2),
                    ("vaadfodersystem", ControlAppliesTo.Property, 3), ("vandsystem", ControlAppliesTo.Property, 4),
                    ("ventilationssystem", ControlAppliesTo.Property, 5),
                    ("siloer-og-roerfoering", ControlAppliesTo.Property, 6),
                    ("staldinventar", ControlAppliesTo.Property, 7), ("gyllepumper", ControlAppliesTo.Property, 8),
                    ("gylleudslusning", ControlAppliesTo.EachSelectedStable, 9),
                    ("gyllekoeling", ControlAppliesTo.Property, 10), ("forsuring", ControlAppliesTo.Property, 11),
                    ("luftrensning", ControlAppliesTo.Property, 12),
                    ("gyllebeholder-aaben", ControlAppliesTo.EachOpenTank, 13),
                    ("gyllebeholder-aaben-alarm", ControlAppliesTo.EachOpenTankWithAlarm, 14),
                    ("gyllebeholder-lukket", ControlAppliesTo.EachClosedTank, 15),
                    ("gyllebeholder-lukket-alarm", ControlAppliesTo.EachClosedTankWithAlarm, 16)
                }));
            Assert.That(set.Templates.Select(x => (x.FallbackRepeatType, x.FallbackRepeatEvery)),
                Is.All.EqualTo(((int?)null, (int?)null)));
            Assert.That(set.Templates.Select(x => x.TemplateKey), Is.EquivalentTo(Shipped().Select(x => x.Key)),
                "every shipped template is in the set");
            Assert.That(set.Templates.Where(x => x.AddedInVersion != null).Select(x => (x.TemplateKey, x.AddedInVersion)),
                Is.EqualTo(new[] { ("vandsystem", (int?)1) }),
                "only Vandsystem came with version 1; the rest default to the file's version");
        });
    }

    [Test]
    public void AFolderWithoutSortOrder_ReadsAsNull()
    {
        const string json = """
            { "key": "x", "version": 1, "folderPath": [ { "key": "f", "name": "F" } ], "type": "ScheduledControl",
              "da": { "name": "X", "description": null }, "fields": [] }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var definition = EmbeddedLockedTemplateSource.Normalize(EmbeddedLockedTemplateSource.Parse(stream, "inline"));
        Assert.That(definition.FolderPath.Single().SortOrder, Is.Null);
    }

    private static string OptionKeys(LockedFieldDefinition field) => string.Join(",", field.Options.Select(x => x.Key));

    private static RuleActionValue Parse(string? value)
    {
        Assert.That(RuleActionValue.TryParse(value, out var parsed), Is.True, value);
        return parsed;
    }
}
