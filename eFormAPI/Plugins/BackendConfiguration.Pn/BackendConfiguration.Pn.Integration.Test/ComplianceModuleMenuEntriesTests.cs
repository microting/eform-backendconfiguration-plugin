namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.PluginMenuSyncService;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;

/// <summary>
/// M1: switched on, the compliance module has its own menu, Egenkontrol, Tjeklister, Ejendomme ▸ (Oversigt, Opsætning,
/// Områder) and Medarbejdere ▸ (Oversigt, Opsætning), every row admin only, written in one transaction. Off removes
/// them all. A tenant that still has the old single "Compliance (ny)" link (switched on before M1) loses it at the next
/// startup or switch-on. Switched off, the menu is exactly today's.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleMenuEntriesTests : ComplianceModuleTestBase
{
    private const string Prefix = "backend-configuration-pn-compliance";
    private const string Root = "/plugins/backend-configuration-pn/compliance-module";
    private const string Legacy = EformBackendConfigurationPlugin.LegacyComplianceModuleMenuE2EId;

    private static readonly string[] Groups = [$"{Prefix}-ejendomme", $"{Prefix}-medarbejdere"];

    private static List<string> AllE2EIds() => EformBackendConfigurationPlugin.ComplianceModuleMenuE2EIds();

    private async Task<List<MenuItem>> ModuleRowsAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        var ids = AllE2EIds();
        return await db.MenuItems.AsNoTracking()
            .Include(x => x.MenuItemSecurityGroups).ThenInclude(x => x.SecurityGroup)
            .Include(x => x.Translations)
            .Where(x => ids.Contains(x.E2EId))
            .OrderBy(x => x.Id)
            .ToListAsync();
    }

    private async Task<int> ModuleTemplateCountAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        var ids = AllE2EIds();
        return await db.MenuTemplates.CountAsync(x => ids.Contains(x.E2EId));
    }

    private async Task<(int Items, int Templates)> LegacyCountsAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        return (await db.MenuItems.CountAsync(x => x.E2EId == Legacy), await db.MenuTemplates.CountAsync(x => x.E2EId == Legacy));
    }

    /// <summary>Every row of the tenant's menu, as "parent E2EId > E2EId", in the order the host shows them.</summary>
    private async Task<List<string>> MenuSnapshotAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        var rows = await db.MenuItems.AsNoTracking().Include(x => x.Translations).ToListAsync();
        return rows.OrderBy(x => x.ParentId == null ? x.Position : rows.Single(p => p.Id == x.ParentId).Position)
            .ThenBy(x => x.ParentId == null ? -1 : x.Position).ThenBy(x => x.Id)
            .Select(x => $"{rows.SingleOrDefault(p => p.Id == x.ParentId)?.E2EId} > {x.E2EId} {x.Link} "
                         + string.Join(",", x.Translations.OrderBy(t => t.LocaleName).Select(t => t.Name)))
            .ToList();
    }

    /// <summary>A tenant switched on before M1: the flag on and the old single link with the admin group.</summary>
    private async Task ArrangeLegacyTenantAsync()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange: on");
        var sync = new PluginMenuSyncService(CreateBaseContext());
        sync.RemoveEntries(AllE2EIds());
        var legacy = new PluginMenuItemModel
        {
            Name = "Compliance (new)", E2EId = Legacy, Link = $"{Root}/templates", Type = MenuItemTypeEnum.Link, Position = 17,
            MenuTemplate = new PluginMenuTemplateModel
            {
                Name = "Compliance (new)", E2EId = Legacy, DefaultLink = $"{Root}/templates", Permissions = [],
                Translations = [new() { LocaleName = LocaleNames.Danish, Name = "Compliance (ny)", Language = LanguageNames.Danish }]
            },
            Translations = [new() { LocaleName = LocaleNames.Danish, Name = "Compliance (ny)", Language = LanguageNames.Danish }]
        };
        sync.EnsureAdminOnlyEntries(PluginRowId, [legacy], new Dictionary<string, string>(), []);
        Assert.That(await LegacyCountsAsync(), Is.EqualTo((1, 1)), "arrange: the old link");
        Assert.That(await ModuleRowsAsync(), Is.Empty, "arrange: none of the new entries");
    }

    private async Task AssertTheModulesMenuAsync()
    {
        var rows = await ModuleRowsAsync();
        Assert.That(rows.Select(x => x.E2EId), Is.EquivalentTo(AllE2EIds()), "one row per entry and page");
        var byE2EId = rows.ToDictionary(x => x.E2EId);
        Assert.Multiple(() =>
        {
            foreach (var row in rows)
            {
                Assert.That(row.MenuItemSecurityGroups.Select(x => x.SecurityGroup.Name), Is.EqualTo(new[] { AdminGroupName }),
                    $"{row.E2EId} is admin only");
                Assert.That(row.Translations, Has.Count.EqualTo(4), row.E2EId);
            }

            var roots = new[] { $"{Prefix}-egenkontrol", $"{Prefix}-tjeklister", Groups[0], Groups[1] }.Select(x => byE2EId[x]).ToList();
            Assert.That(roots.Select(x => x.ParentId), Has.All.Null);
            Assert.That(roots.Select(x => x.Position), Is.Ordered.Ascending.And.Unique, "in René's order, at the end");
            Assert.That(roots.Select(x => x.IconName), Is.EqualTo(new[] { "verified", "library_books", "home_work", "group" }));
            Assert.That(roots.Select(x => x.Type), Is.EqualTo(new[]
                { MenuItemTypeEnum.Link, MenuItemTypeEnum.Link, MenuItemTypeEnum.Dropdown, MenuItemTypeEnum.Dropdown }));
            Assert.That(byE2EId[$"{Prefix}-egenkontrol"].Link, Is.EqualTo($"{Root}/program"));
            Assert.That(byE2EId[$"{Prefix}-tjeklister"].Link, Is.EqualTo($"{Root}/templates"));

            string[] Children(string group) => rows.Where(x => x.ParentId == byE2EId[group].Id).OrderBy(x => x.Position)
                .Select(x => $"{x.Link} {x.Translations.Single(t => t.LocaleName == LocaleNames.Danish).Name}").ToArray();
            Assert.That(Children(Groups[0]), Is.EqualTo(new[]
            {
                $"{Root}/properties/overview Oversigt", $"{Root}/properties/setup Opsætning", $"{Root}/areas Områder"
            }));
            Assert.That(Children(Groups[1]), Is.EqualTo(new[] { $"{Root}/workers/overview Oversigt", $"{Root}/workers/setup Opsætning" }));
        });
        Assert.That(await ModuleTemplateCountAsync(), Is.EqualTo(7), "one template per link; groups have none");
        Assert.That(await LegacyCountsAsync(), Is.EqualTo((0, 0)), "no old \"Compliance (ny)\" link");
    }

    [Test]
    public async Task On_CreatesTheFourEntriesAndTheirPages_AdminOnly()
    {
        var result = await CreateService().SetAsync(true);

        Assert.That(result.Success, Is.True, result.Message);
        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task OnOffOn_EachTimeTheSameMenu_AndOffRestoresTodaysMenuExactly()
    {
        var today = await MenuSnapshotAsync();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "on twice changes nothing");
        await AssertTheModulesMenuAsync();
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);

        Assert.That(await ModuleRowsAsync(), Is.Empty);
        Assert.That(await ModuleTemplateCountAsync(), Is.Zero);
        Assert.That(await MenuSnapshotAsync(), Is.EqualTo(today), "off: exactly the menu before");

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task Off_ThenStartupAndHostTemplatePass_AddNothing()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True, "arrange");

        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().GetNavigationMenu(null!));
        RunSeedDatabase();

        Assert.That(await ModuleRowsAsync(), Is.Empty);
        Assert.That(await ModuleTemplateCountAsync(), Is.Zero);
    }

    [Test]
    public async Task On_ThenStartupAndHostTemplatePass_KeepOneOfEach()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");

        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        RunSeedDatabase();

        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task Off_WhenTheDeleteFails_EveryRowStays()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var failing = new FailingCommands(int.MaxValue, "DELETE", "FROM `MenuTemplates`");

        var result = await CreateService(baseInterceptor: failing).SetAsync(false);

        Assert.That(failing.Failed, Is.GreaterThan(0), "the interceptor matched the template delete");
        Assert.That(result.Success, Is.False);
        Assert.That(await IsOnAsync(), Is.True);
        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task On_WithoutAdminGroup_WritesNothing_AndKeepsTheOldLink()
    {
        await ArrangeLegacyTenantAsync();
        await RenameAdminGroupAsync();

        var result = await CreateService().SetAsync(true);

        Assert.That(result.Success, Is.False);
        Assert.That(await ModuleRowsAsync(), Is.Empty);
        Assert.That(await ModuleTemplateCountAsync(), Is.Zero);
        Assert.That(await LegacyCountsAsync(), Is.EqualTo((1, 1)), "the removal of the old link rolled back too");
    }

    [Test]
    public async Task Startup_TenantWithTheOldLink_GetsTheNewMenu()
    {
        await ArrangeLegacyTenantAsync();

        RunSeedDatabase();

        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task SwitchOn_TenantWithTheOldLink_GetsTheNewMenu()
    {
        await ArrangeLegacyTenantAsync();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);

        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task Startup_RemovesAHandAddedGroup_FromAPage()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var groupId = await LederTestData.NewGroupAsync(BaseDbContext, $"Driftsledere {Guid.NewGuid():N}");
        var page = (await ModuleRowsAsync()).Single(x => x.E2EId == $"{Prefix}-medarbejdere-opsaetning");
        BaseDbContext.MenuItemSecurityGroups.Add(new MenuItemSecurityGroup { MenuItemId = page.Id, SecurityGroupId = groupId });
        await BaseDbContext.SaveChangesAsync();
        BaseDbContext.ChangeTracker.Clear();

        RunSeedDatabase();

        await AssertTheModulesMenuAsync();
    }

    [Test]
    public async Task Startup_APageTheAdminDeleted_StaysDeleted()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var page = (await ModuleRowsAsync()).Single(x => x.E2EId == $"{Prefix}-ejendomme-omraader");
        await BaseDbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == page.Id).ExecuteDeleteAsync();
        await BaseDbContext.MenuItemTranslations.Where(x => x.MenuItemId == page.Id).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == page.Id).ExecuteDeleteAsync();

        RunSeedDatabase();

        var rows = await ModuleRowsAsync();
        Assert.That(rows.Select(x => x.E2EId), Does.Not.Contain($"{Prefix}-ejendomme-omraader"));
        Assert.That(rows, Has.Count.EqualTo(AllE2EIds().Count - 1));
    }

    [Test]
    public async Task Off_ARowTheAdminPutUnderAGroup_MovesToTheRoot()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var group = (await ModuleRowsAsync()).Single(x => x.E2EId == Groups[0]);
        await BaseDbContext.MenuItems.Where(x => x.E2EId == "core-entry")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentId, group.Id));

        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);

        Assert.That(await ModuleRowsAsync(), Is.Empty);
        var core = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == "core-entry");
        Assert.That(core.ParentId, Is.Null);
    }
}
