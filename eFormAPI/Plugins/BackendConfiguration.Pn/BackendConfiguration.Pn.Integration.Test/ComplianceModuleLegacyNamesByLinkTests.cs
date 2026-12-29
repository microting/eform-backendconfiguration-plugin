namespace BackendConfiguration.Pn.Integration.Test;

using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;

/// <summary>
/// M2, an old entry an admin moved into the Admin group: the menu editor gave it the group's E2EId ("advanced") and
/// no template, so only its exact link still says what it is. It gets " (gammel)" like any covered entry; another
/// entry moved the same way (Compliance › statistics), a non-link and a link that only starts with the covered link
/// are left alone.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleLegacyNamesByLinkTests : ComplianceModuleTestBase
{
    private const string AdminE2EId = "advanced";
    private const string PropertiesLink = "/plugins/backend-configuration-pn/properties";

    private int _movedId;
    private int _statisticsId;
    private int _dropdownId;
    private int _prefixId;

    /// <summary>
    /// Admin › Ejendomme and Admin › Compliance (statistics) as stored on a tenant where the admin moved them: E2EId
    /// "advanced", under the group, no template. Plus a group with the covered link and a link under it.
    /// </summary>
    [SetUp]
    public async Task MoveIntoAdminGroup()
    {
        var admin = Group("Admin", AdminE2EId);
        var dropdown = Group("Not a link", "not-a-link", PropertiesLink);
        var prefix = new MenuItem
        {
            Name = "Prefix", E2EId = AdminE2EId, Link = PropertiesLink + "/overview", Type = MenuItemTypeEnum.Link,
            Position = 9, Translations = [Translation("Ejendomme under")]
        };
        BaseDbContext.MenuItems.AddRange(admin, dropdown, prefix);
        await BaseDbContext.SaveChangesAsync();
        _dropdownId = dropdown.Id;
        _prefixId = prefix.Id;

        _movedId = await MoveAsync("backend-configuration-pn-properties", admin.Id);
        _statisticsId = await MoveAsync("backend-configuration-pn-statistics", admin.Id);
        BaseDbContext.ChangeTracker.Clear();
        Assert.That((await NamesAsync(_movedId))[LocaleNames.Danish], Is.EqualTo("Ejendomme"), "arrange");
    }

    private static MenuItem Group(string name, string e2eId, string link = "") => new()
    {
        Name = name, E2EId = e2eId, Link = link, Type = MenuItemTypeEnum.Dropdown, Position = 8,
        Translations = [Translation(name)]
    };

    private static MenuItemTranslation Translation(string name) =>
        new() { Name = name, LocaleName = LocaleNames.Danish, Language = "Dansk" };

    private async Task<int> MoveAsync(string e2eId, int parentId)
    {
        var id = await BaseDbContext.MenuItems.Where(x => x.E2EId == e2eId).Select(x => x.Id).SingleAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ParentId, parentId)
            .SetProperty(x => x.E2EId, AdminE2EId)
            .SetProperty(x => x.MenuTemplateId, (int?)null));
        return id;
    }

    private async Task<Dictionary<string, string>> NamesAsync(int id)
    {
        await using var db = CreateFreshBaseDbContext();
        return await db.MenuItemTranslations.AsNoTracking().Where(t => t.MenuItemId == id)
            .ToDictionaryAsync(t => t.LocaleName, t => t.Name);
    }

    private async Task SetDanishNameAsync(int id, string name)
    {
        await using var db = CreateFreshBaseDbContext();
        await db.MenuItemTranslations.Where(t => t.MenuItemId == id && t.LocaleName == LocaleNames.Danish)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, name));
    }

    /// <summary>A row as stored: E2EId, link, type, parent, position, icon, template, groups and names.</summary>
    private async Task<string> RowAsync(int id)
    {
        await using var db = CreateFreshBaseDbContext();
        var x = await db.MenuItems.AsNoTracking().Include(r => r.Translations).Include(r => r.MenuItemSecurityGroups)
            .SingleAsync(r => r.Id == id);
        return $"{x.E2EId} {x.Link} {x.Type} parent={x.ParentId} pos={x.Position} icon={x.IconName} "
               + $"template={x.MenuTemplateId} groups="
               + string.Join(",", x.MenuItemSecurityGroups.Select(g => g.SecurityGroupId).Order()) + " "
               + string.Join("|", x.Translations.OrderBy(t => t.LocaleName).Select(t => $"{t.LocaleName}={t.Name}"));
    }

    private async Task<List<string>> RowsAsync(params int[] ids)
    {
        var rows = new List<string>();
        foreach (var id in ids)
        {
            rows.Add(await RowAsync(id));
        }

        return rows;
    }

    [Test]
    public async Task On_AMovedEntryFoundByItsLink_GetsTheSuffix_AndOff_TakesItOff()
    {
        var before = await NamesAsync(_movedId);
        var row = await RowAsync(_movedId);

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);

        var on = await NamesAsync(_movedId);
        Assert.That(on[LocaleNames.Danish], Is.EqualTo("Ejendomme (gammel)"));
        Assert.That(on[LocaleNames.English], Is.EqualTo(before[LocaleNames.English] + " (old)"));
        Assert.That(on[LocaleNames.German], Is.EqualTo(before[LocaleNames.German] + " (alt)"));
        Assert.That(on[LocaleNames.Ukrainian], Is.EqualTo(before[LocaleNames.Ukrainian] + " (старе)"));

        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);

        Assert.That(await NamesAsync(_movedId), Is.EqualTo(before));
        Assert.That(await RowAsync(_movedId), Is.EqualTo(row), "E2EId, parent, position, icon, groups unchanged");
    }

    [Test]
    public async Task OnTwice_AndStartup_NeverDoubleTheSuffix_OnAMovedEntry()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        var once = await RowAsync(_movedId);

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        RunSeedDatabase();
        RunSeedDatabase();

        Assert.That(await RowAsync(_movedId), Is.EqualTo(once));
        Assert.That((await NamesAsync(_movedId))[LocaleNames.Danish], Is.EqualTo("Ejendomme (gammel)"));
    }

    [Test]
    public async Task Startup_MarksAMovedEntry()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        await SetDanishNameAsync(_movedId, "Ejendomme"); // as before this fix: the startup pass did not find it

        RunSeedDatabase();

        Assert.That((await NamesAsync(_movedId))[LocaleNames.Danish], Is.EqualTo("Ejendomme (gammel)"));
    }

    [Test]
    public async Task TheMovedStatisticsEntry_ANonLink_AndALongerLink_StayUnchanged()
    {
        int[] ids = [_statisticsId, _dropdownId, _prefixId];
        var before = await RowsAsync(ids);
        Assert.That(before[0], Does.StartWith($"{AdminE2EId} /plugins/backend-configuration-pn/statistics "), "arrange");

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That(await RowsAsync(ids), Is.EqualTo(before), "on");
        RunSeedDatabase();
        Assert.That(await RowsAsync(ids), Is.EqualTo(before), "startup");
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);
        Assert.That(await RowsAsync(ids), Is.EqualTo(before), "off");
    }
}
