#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test;

/// <summary>
/// M1: the compliance module's own menu. Switched on it is Egenkontrol, Tjeklister, Ejendomme ▸ (Oversigt, Opsætning,
/// Områder) and Medarbejdere ▸ (Oversigt, Opsætning), in that order, named in da, en, de and uk, with no link
/// prefixing another (the host marks a link active on every URL it prefixes).
/// </summary>
[TestFixture]
public class ComplianceModuleMenuEntriesTests
{
    private const string Root = "/plugins/backend-configuration-pn/compliance-module";
    private const string Prefix = "backend-configuration-pn-compliance";

    private static List<PluginMenuItemModel> Entries() => EformBackendConfigurationPlugin.ComplianceModuleMenuEntries();

    /// <summary>Every link: the root links, then the groups' pages.</summary>
    private static List<PluginMenuItemModel> Links()
    {
        var entries = Entries();
        return entries.Where(x => x.Type == MenuItemTypeEnum.Link).Concat(entries.SelectMany(x => x.ChildItems)).ToList();
    }

    private static string Names(List<PluginMenuTranslationModel> translations) =>
        string.Join(" | ", new[] { LocaleNames.Danish, LocaleNames.English, LocaleNames.German, LocaleNames.Ukrainian }
            .Select(locale => translations.Single(t => t.LocaleName == locale).Name));

    /// <summary>Each entry and page as "E2EId (type) link: da | en | de | uk", pages indented.</summary>
    private static List<string> Shape() =>
        Entries().SelectMany(entry => entry.ChildItems.OrderBy(c => c.Position)
                .Select(c => $"  {c.E2EId} {c.Link}: {Names(c.Translations)}")
                .Prepend($"{entry.E2EId} ({entry.Type}) {entry.Link}: {Names(entry.Translations)}"))
            .ToList();

    [Test]
    public void Entries_AreTheFourOfTheDesign_WithTheirPages_InOrder()
    {
        Assert.That(Shape(), Is.EqualTo(new[]
        {
            $"{Prefix}-egenkontrol (Link) {Root}/program: Egenkontrol | Egenkontrol | Egenkontrol | Egenkontrol",
            $"{Prefix}-tjeklister (Link) {Root}/templates: Tjeklister | Checklists | Checklisten | Чек-листи",
            $"{Prefix}-ejendomme (Dropdown) : Ejendomme | Properties | Liegenschaften | Обʼєкти",
            $"  {Prefix}-ejendomme-oversigt {Root}/properties/overview: Oversigt | Overview | Übersicht | Огляд",
            $"  {Prefix}-ejendomme-opsaetning {Root}/properties/setup: Opsætning | Setup | Einrichtung | Налаштування",
            $"  {Prefix}-ejendomme-omraader {Root}/areas: Områder | Areas | Bereiche | Зони",
            $"{Prefix}-medarbejdere (Dropdown) : Medarbejdere | Workers | Mitarbeiter | Працівники",
            $"  {Prefix}-medarbejdere-oversigt {Root}/workers/overview: Oversigt | Overview | Übersicht | Огляд",
            $"  {Prefix}-medarbejdere-opsaetning {Root}/workers/setup: Opsætning | Setup | Einrichtung | Налаштування",
        }));
    }

    [Test]
    public void Entries_RootPositionsAscend_AndEveryLinkHasItsOwnTemplate()
    {
        var entries = Entries();
        Assert.That(entries.Select(x => x.Position), Is.Ordered.Ascending);
        Assert.That(entries.Select(x => x.Position).Distinct().Count(), Is.EqualTo(entries.Count));
        var links = Links();
        Assert.That(links, Has.Count.EqualTo(7));
        foreach (var link in links)
        {
            Assert.That(link.Type, Is.EqualTo(MenuItemTypeEnum.Link), link.E2EId);
            Assert.That(link.MenuTemplate.E2EId, Is.EqualTo(link.E2EId));
            Assert.That(link.MenuTemplate.DefaultLink, Is.EqualTo(link.Link));
            Assert.That(link.MenuTemplate.Permissions, Is.Empty, "admin only through the security group, not a permission");
            Assert.That(Names(link.MenuTemplate.Translations), Is.EqualTo(Names(link.Translations)));
        }

        Assert.That(entries.Where(x => x.Type == MenuItemTypeEnum.Dropdown).Select(x => x.MenuTemplate), Has.All.Null,
            "a group has no template, as Halebid and Kemi");
    }

    [Test]
    public void NoLink_PrefixesAnother()
    {
        var links = Links().Select(x => x.Link).ToList();
        foreach (var link in links)
        {
            Assert.That(links.Where(other => other != link && other.StartsWith(link + "/")), Is.Empty,
                $"{link} would be marked active on another entry's page");
        }
    }

    [Test]
    public void E2EIds_ListEveryEntryAndPage_AndEveryRootEntryHasAnIcon()
    {
        var e2eIds = EformBackendConfigurationPlugin.ComplianceModuleMenuE2EIds();
        Assert.That(e2eIds, Has.Count.EqualTo(9));
        Assert.That(e2eIds, Is.Unique);
        Assert.That(e2eIds, Does.Not.Contain(EformBackendConfigurationPlugin.LegacyComplianceModuleMenuE2EId));
        Assert.That(Entries().Select(x => EformBackendConfigurationPlugin.ComplianceModuleMenuIcons[x.E2EId]),
            Is.EqualTo(new[] { "verified", "library_books", "home_work", "group" }));
    }
}
