using System.Collections.Generic;
using System.Linq;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test;

/// <summary>
/// The Halebid (tail biting) web pages hang under one menu group, one child per page, instead of one link to a page
/// with in-page tabs. The group keeps the old link's E2EId and position, so PluginMenuSyncService can turn an existing
/// tenant's link row into it.
/// </summary>
[TestFixture]
public class TailBiteMenuTests
{
    private const string GroupE2EId = "backend-configuration-pn-tail-bite";

    /// <summary>Path, Danish, English, German, Ukrainian name and icon of each page, in menu order.</summary>
    private static readonly (string Path, string Danish, string English, string German, string Ukrainian, string Icon)[] Pages =
    [
        ("overview", "Overblik", "Overview", "Überblick", "Огляд", "dashboard"),
        ("outbreaks", "Udbrud", "Outbreaks", "Ausbrüche", "Спалахи", "warning"),
        ("registrations", "Registreringer", "Registrations", "Registrierungen", "Реєстрації", "list_alt"),
        ("locations", "Lokationer og QR", "Locations and QR", "Standorte und QR", "Локації та QR", "qr_code_2"),
        ("rules", "Udbrudsregler", "Outbreak rules", "Ausbruchsregeln", "Правила спалахів", "rule"),
        ("action-types", "Handlingstyper", "Action types", "Maßnahmenarten", "Типи дій", "checklist_rtl"),
        ("reports", "Rapporter", "Reports", "Berichte", "Звіти", "bar_chart"),
    ];

    private static List<PluginMenuItemModel> Menu() =>
        new EformBackendConfigurationPlugin().GetNavigationMenu(null!);

    private static PluginMenuItemModel Group() => Menu().Single(i => i.E2EId == GroupE2EId);

    private static string Name(IEnumerable<PluginMenuTranslationModel> translations, string locale) =>
        translations.Single(t => t.LocaleName == locale).Name;

    [Test]
    public void TailBitingIsADropdownGroupAtTheOldLinksPosition()
    {
        var group = Group();

        Assert.That(group.Type, Is.EqualTo(MenuItemTypeEnum.Dropdown));
        Assert.That(group.Name, Is.EqualTo("Dropdown"));
        Assert.That(group.Link, Is.Empty);
        Assert.That(group.MenuTemplate, Is.Null);
        Assert.That(group.Position, Is.EqualTo(14));
        Assert.That(Name(group.Translations, LocaleNames.Danish), Is.EqualTo("Halebid"));
        Assert.That(Name(group.Translations, LocaleNames.English), Is.EqualTo("Tail biting"));
        Assert.That(Name(group.Translations, LocaleNames.German), Is.EqualTo("Schwanzbeißen"));
        Assert.That(Name(group.Translations, LocaleNames.Ukrainian), Is.EqualTo("Кусання хвостів"));
        Assert.That(EformBackendConfigurationPlugin.DefaultMenuIcons[GroupE2EId], Is.EqualTo("pets"));
    }

    [Test]
    public void TheGroupHasOneLinkPerPageInOrder()
    {
        var children = Group().ChildItems.OrderBy(c => c.Position).ToList();

        Assert.That(children.Select(c => c.Position), Is.EqualTo(Enumerable.Range(0, Pages.Length)));
        foreach (var (child, page) in children.Zip(Pages))
        {
            var e2eId = $"{GroupE2EId}-{page.Path}";
            var link = $"/plugins/backend-configuration-pn/tail-bite/{page.Path}";
            Assert.That(child.Type, Is.EqualTo(MenuItemTypeEnum.Link));
            Assert.That(child.E2EId, Is.EqualTo(e2eId));
            Assert.That(child.Link, Is.EqualTo(link));
            Assert.That(child.MenuTemplate.E2EId, Is.EqualTo(e2eId));
            Assert.That(child.MenuTemplate.DefaultLink, Is.EqualTo(link));
            Assert.That(child.MenuTemplate.Permissions, Is.Empty, "open to every plugin user; the endpoints check access per property");
            foreach (var translations in new[] { child.Translations, child.MenuTemplate.Translations })
            {
                Assert.That(translations, Has.Count.EqualTo(4));
                Assert.That(Name(translations, LocaleNames.Danish), Is.EqualTo(page.Danish));
                Assert.That(Name(translations, LocaleNames.English), Is.EqualTo(page.English));
                Assert.That(Name(translations, LocaleNames.German), Is.EqualTo(page.German));
                Assert.That(Name(translations, LocaleNames.Ukrainian), Is.EqualTo(page.Ukrainian));
            }
        }
    }

    [Test]
    public void EveryPageHasItsIcon()
    {
        foreach (var page in Pages)
        {
            Assert.That(EformBackendConfigurationPlugin.DefaultMenuIcons[$"{GroupE2EId}-{page.Path}"], Is.EqualTo(page.Icon), page.Path);
        }
    }
}
