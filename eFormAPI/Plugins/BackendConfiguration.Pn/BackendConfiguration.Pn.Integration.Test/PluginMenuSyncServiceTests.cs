namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.PluginMenuSyncService;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Permissions;

/// <summary>
/// PluginMenuSyncService (Plan E ruling E-04): the host seeds a plugin's menu entries
/// only on install, so an existing tenant would never see the Kemi group. The sync runs
/// from SeedDatabase at every startup and adds a menu entry whose template the tenant
/// has never had. The template is the "offered once" marker: an admin who deletes Kemi
/// in the menu editor keeps its template, so the sync leaves it deleted.
///
/// <para>Each fixture owns its MariaDB container, so the Angular menu tables are this
/// fixture's alone; every test starts from one core menu entry and the plugin row.
/// Positions are asserted relative to the existing menu only.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PluginMenuSyncServiceTests : TestBaseSetup
{
    private const string PluginId = "eform-backend-configuration-plugin";
    private const string GroupE2EId = "backend-configuration-pn-chemicals";
    private const string InventoryE2EId = "backend-configuration-pn-chemicals-inventory";
    private const string LocationsE2EId = "backend-configuration-pn-chemicals-locations";
    private const string PermissionsE2EId = "backend-configuration-pn-chemicals-permissions";
    private const string SettingsE2EId = "backend-configuration-pn-chemicals-settings";
    private const string HistoryE2EId = "backend-configuration-pn-chemicals-history";
    private const string LaterChildE2EId = "backend-configuration-pn-chemicals-later-child";
    private const string TailBiteE2EId = "backend-configuration-pn-tail-bite";
    private const string NotificationsE2EId = "backend-configuration-pn-notifications";

    /// <summary>The five Kemi children in menu order.</summary>
    private static readonly string[] AllChildren = [InventoryE2EId, LocationsE2EId, PermissionsE2EId, SettingsE2EId, HistoryE2EId];

    // eFormAPI.Web.Hosting.Enums.PluginStatus lives in the host, which the tests cannot reference.
    private const int Disabled = 1;
    private const int Enabled = 2;

    private int _pluginRowId;
    private string _adminOnlyMarker = "";

    [SetUp]
    public async Task ResetTheMenuTables()
    {
        await BaseDbContext.MenuItemSecurityGroups.ExecuteDeleteAsync();
        await BaseDbContext.MenuItemTranslations.ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.ParentId != null).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplateTranslations.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplatePermissions.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplates.ExecuteDeleteAsync();
        await BaseDbContext.EformPlugins.ExecuteDeleteAsync();

        // The core menu the host seeds before any plugin.
        BaseDbContext.MenuItems.Add(new MenuItem
        {
            Name = "Core entry", E2EId = "core-entry", Link = "/core", Type = MenuItemTypeEnum.Link, Position = 3
        });
        var plugin = new EformPlugin { PluginId = PluginId, ConnectionString = "test", Status = Enabled };
        BaseDbContext.EformPlugins.Add(plugin);
        await BaseDbContext.SaveChangesAsync();
        _pluginRowId = plugin.Id;
        _adminOnlyMarker = $"Test:NotificationsMenuAdminOnlyApplied:{Guid.NewGuid():N}";
        BaseDbContext.ChangeTracker.Clear();
    }

    [Test]
    public async Task FreshInstall_TheSyncWritesNothing_AndTheHostLoadGivesKemiOnce()
    {
        var before = await SnapshotAsync();

        Assert.That(Run(Menu()), Is.EqualTo(0));
        Assert.That(await SnapshotAsync(), Is.EqualTo(before), "a fresh install belongs to the host's full loader");

        await InstallAsTheHostDoesAsync(Menu());
        Assert.That(Run(Menu()), Is.EqualTo(0), "the host loaded every template, so nothing is missing");

        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == GroupE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == PermissionsE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == SettingsE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == InventoryE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == LocationsE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == HistoryE2EId), Is.EqualTo(1));
    }

    /// <summary>E3: a tenant with Rettigheder and Indstillinger (E2) gets Beholdning and Lokationer in front of them, and Historik after them, on its next startup.</summary>
    [Test]
    public async Task ExistingTenantWithKemiButWithoutInventory_GetsBeholdningFirstUnderTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), InventoryE2EId, LocationsE2EId, HistoryE2EId));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == InventoryE2EId), Is.False, "arrange: an E2 tenant");

        Assert.That(Run(Menu()), Is.EqualTo(3), "only the three new children");

        await AssertLinkChildAsync(InventoryE2EId, "inventory", 0, "Beholdning", "Inventory", "Bestand", "Запаси");
        await AssertChildOrderAsync(AllChildren);
        Assert.That(Run(Menu()), Is.EqualTo(0), "and a second startup adds nothing");
    }

    /// <summary>A tenant that has Beholdning but not yet Lokationer gets Lokationer second, under the group.</summary>
    [Test]
    public async Task ExistingTenantWithInventoryButWithoutLocations_GetsLokationerSecondUnderTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), LocationsE2EId, HistoryE2EId));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == LocationsE2EId), Is.False, "arrange: no Lokationer yet");

        Assert.That(Run(Menu()), Is.EqualTo(2), "only Lokationer and Historik, which that tenant has not seen either");

        await AssertLinkChildAsync(LocationsE2EId, "locations", 1, "Lokationer", "Locations", "Standorte", "Локації");
        await AssertChildOrderAsync(AllChildren);
        Assert.That(Run(Menu()), Is.EqualTo(0), "and a second startup adds nothing");
    }

    /// <summary>A tenant that has the four other Kemi screens but not Historik gets Historik last, under the group.</summary>
    [Test]
    public async Task ExistingTenantWithoutHistory_GetsHistorikLastUnderTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), HistoryE2EId));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == HistoryE2EId), Is.False, "arrange: no Historik yet");

        Assert.That(Run(Menu()), Is.EqualTo(1), "only the new child");

        await AssertLinkChildAsync(HistoryE2EId, "history", 4, "Historik", "History", "Verlauf", "Історія");
        await AssertChildOrderAsync(AllChildren);
        Assert.That(Run(Menu()), Is.EqualTo(0), "and a second startup adds nothing");
    }

    /// <summary>
    /// The admin deleted Lokationer and saved the menu, so the editor renumbered the rest 0, 1, 2. Historik (4)
    /// still lands last, and the sync neither brings Lokationer back nor moves the admin's rows.
    /// </summary>
    [Test]
    public async Task ANewLastChild_StaysLast_WhenTheAdminRemovedAChildAndRenumberedTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), HistoryE2EId));
        var locations = await BaseDbContext.MenuItems.SingleAsync(x => x.E2EId == LocationsE2EId);
        await BaseDbContext.MenuItemTranslations.Where(x => x.MenuItemId == locations.Id).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == locations.Id).ExecuteDeleteAsync();
        BaseDbContext.ChangeTracker.Clear();
        await RenumberAsync((InventoryE2EId, 0), (PermissionsE2EId, 1), (SettingsE2EId, 2));

        Assert.That(Run(Menu()), Is.EqualTo(1), "Historik only: Lokationer's template is still there, so it stays deleted");

        await AssertChildOrderAsync(InventoryE2EId, PermissionsE2EId, SettingsE2EId, HistoryE2EId);
        Assert.That((await ChildrenOfTheGroupAsync()).Select(x => x.Position), Is.EqualTo(new[] { 0, 1, 2, 4 }),
            "the admin's rows keep their places");
    }

    /// <summary>
    /// m-13 for a child in the middle: the admin saved the menu, so Beholdning 0, Rettigheder 1, Indstillinger 2.
    /// Lokationer (1) must land between Beholdning and Rettigheder, not tie with Rettigheder.
    /// </summary>
    [Test]
    public async Task ANewMiddleChild_TakesItsPlace_WhenTheAdminRenumberedTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), LocationsE2EId, HistoryE2EId));
        await RenumberAsync((InventoryE2EId, 0), (PermissionsE2EId, 1), (SettingsE2EId, 2));

        Assert.That(Run(Menu()), Is.EqualTo(2), "Lokationer and Historik");

        await AssertChildOrderAsync(AllChildren);
    }

    [Test]
    public async Task ExistingTenantWithoutKemi_GetsTheGroupAndItsChildOnTheNextStartup()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        var lastRootPosition = await BaseDbContext.MenuItems.Where(x => x.ParentId == null).MaxAsync(x => x.Position);

        Assert.That(Run(Menu()), Is.EqualTo(6), "the group and its five children");

        var group = await BaseDbContext.MenuItems.AsNoTracking()
            .Include(x => x.Translations).SingleAsync(x => x.E2EId == GroupE2EId);
        Assert.That(group.Type, Is.EqualTo(MenuItemTypeEnum.Dropdown));
        Assert.That(group.Name, Is.EqualTo("Dropdown"));
        Assert.That(group.ParentId, Is.Null);
        Assert.That(group.MenuTemplateId, Is.Null);
        Assert.That(group.IsInternalLink, Is.True);
        Assert.That(group.Position, Is.GreaterThan(lastRootPosition), "appended after every existing entry");
        AssertNames(group.Translations.Select(t => (t.LocaleName, t.Name, t.Language)),
            "Kemi", "Chemicals", "Chemikalien", "Хімікати");

        await AssertLinkChildAsync(PermissionsE2EId, "permissions", 2, "Rettigheder", "Permissions", "Berechtigungen", "Дозволи");
        await AssertChildOrderAsync(AllChildren);
    }

    /// <summary>A tenant that already got Kemi with Rettigheder only (E1) gets Beholdning, Lokationer, Indstillinger and Historik on its next startup.</summary>
    [Test]
    public async Task ExistingTenantWithKemiButWithoutSettings_GetsTheNewChildUnderTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), InventoryE2EId, LocationsE2EId, SettingsE2EId, HistoryE2EId));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == SettingsE2EId), Is.False, "arrange: an E1 tenant");

        Assert.That(Run(Menu()), Is.EqualTo(4), "only the four new children");

        await AssertLinkChildAsync(SettingsE2EId, "settings", 3, "Indstillinger", "Settings", "Einstellungen", "Налаштування");
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == GroupE2EId), Is.EqualTo(1));
        await AssertChildOrderAsync(AllChildren);
        Assert.That(Run(Menu()), Is.EqualTo(0), "and a second startup adds nothing");
    }

    /// <summary>
    /// m-13: the menu editor renumbers a group's children from 0, so on an E2 tenant whose admin saved the
    /// menu Rettigheder holds 0 and Indstillinger 1. Beholdning (0) must still come first, not tie with
    /// Rettigheder and sort after it by id.
    /// </summary>
    [Test]
    public async Task ANewFirstChild_StaysFirst_WhenTheAdminRenumberedTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChildren(Menu(), InventoryE2EId, LocationsE2EId, HistoryE2EId));
        await RenumberAsync((PermissionsE2EId, 0), (SettingsE2EId, 1));

        Assert.That(Run(Menu()), Is.EqualTo(3));

        await AssertChildOrderAsync(AllChildren);
    }

    /// <summary>
    /// The sync keys on the template E2EId, never on the link: a tenant whose Beholdning row carries an older
    /// link (as an unreleased build of this branch wrote it) gets no second Beholdning, and its row is kept.
    /// </summary>
    [Test]
    public async Task AnExistingChildWithAnOlderLink_IsNotAddedAgain()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await BaseDbContext.MenuItems.Where(x => x.E2EId == InventoryE2EId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Link, "/plugins/backend-configuration-pn/chemicals"));
        await BaseDbContext.MenuTemplates.Where(x => x.E2EId == InventoryE2EId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.DefaultLink, "/plugins/backend-configuration-pn/chemicals"));

        Assert.That(Run(Menu()), Is.EqualTo(0));

        var row = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == InventoryE2EId);
        Assert.That(row.Link, Is.EqualTo("/plugins/backend-configuration-pn/chemicals"), "the sync never rewrites a kept row");
        Assert.That(await BaseDbContext.MenuTemplates.CountAsync(x => x.E2EId == InventoryE2EId), Is.EqualTo(1));
    }

    [Test]
    public async Task SecondStartup_AddsNothing()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        Assert.That(Run(Menu()), Is.GreaterThan(0));
        var afterFirst = await SnapshotAsync();

        Assert.That(Run(Menu()), Is.EqualTo(0));

        Assert.That(await SnapshotAsync(), Is.EqualTo(afterFirst));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == GroupE2EId), Is.EqualTo(1));
    }

    [Test]
    public async Task KemiDeletedInTheMenuEditor_IsNotAddedBack()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        Run(Menu());
        await DeleteTheKemiMenuItemsAsync();
        var afterDelete = await SnapshotAsync();

        Assert.That(Run(Menu()), Is.EqualTo(0));

        Assert.That(await SnapshotAsync(), Is.EqualTo(afterDelete));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == GroupE2EId), Is.False);
    }

    [Test]
    public async Task KemiDeletedInTheMenuEditor_IsNotRecreatedWhenALaterReleaseAddsAChild()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        Run(Menu());
        await DeleteTheKemiMenuItemsAsync();

        Assert.That(Run(MenuWithLaterChild()), Is.EqualTo(0),
            "the admin removed the whole group; a new child must not bring it back");

        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == GroupE2EId), Is.False);
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId == LaterChildE2EId), Is.False);
    }

    [Test]
    public async Task ALaterReleaseChild_IsAppendedUnderTheExistingGroup()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        Run(Menu());

        Assert.That(Run(MenuWithLaterChild()), Is.EqualTo(1));

        await AssertChildOrderAsync([.. AllChildren, LaterChildE2EId]);
        Assert.That(await BaseDbContext.MenuTemplates.CountAsync(x => x.E2EId == LaterChildE2EId), Is.EqualTo(1));
    }

    [Test]
    public async Task DisabledPlugin_WritesNothing()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        await BaseDbContext.EformPlugins.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Disabled));
        var before = await SnapshotAsync();

        Assert.That(Run(Menu()), Is.EqualTo(0));

        Assert.That(await SnapshotAsync(), Is.EqualTo(before));

        // Positive control: the same tenant, enabled, does get Kemi. Without it this test
        // would also pass against a sync that ignores the plugin status or does nothing.
        await BaseDbContext.EformPlugins.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Enabled));
        Assert.That(Run(Menu()), Is.EqualTo(6), "the group and its five children");
    }

    /// <summary>
    /// The host's menu editor copies a group's E2EId onto each of its children
    /// (eFormAPI.Web MenuService, <c>E2EId = x.E2EId</c>), so after an admin saves the
    /// menu the Rettigheder link carries the group's id too. A later child must still
    /// land under the Dropdown row, not under that link.
    /// </summary>
    [Test]
    public async Task ALaterReleaseChild_LandsUnderTheGroup_WhenAChildCarriesTheGroupE2EId()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        Run(Menu());
        await BaseDbContext.MenuItems.Where(x => x.E2EId == PermissionsE2EId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.E2EId, GroupE2EId));

        Assert.That(Run(MenuWithLaterChild()), Is.EqualTo(1));

        var group = await BaseDbContext.MenuItems.AsNoTracking()
            .SingleAsync(x => x.E2EId == GroupE2EId && x.Type == MenuItemTypeEnum.Dropdown);
        var later = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == LaterChildE2EId);
        Assert.That(later.ParentId, Is.EqualTo(group.Id));
    }

    /// <summary>The sync is generic: a missing root link gets its template permissions too.</summary>
    [Test]
    public async Task AMissingRootLink_GetsItsTemplateAndItsPermissions()
    {
        await InstallAsTheHostDoesAsync(Menu());
        var lastRootPosition = await BaseDbContext.MenuItems.Where(x => x.ParentId == null).MaxAsync(x => x.Position);
        var menu = Menu();
        menu.Add(Link("backend-configuration-pn-sync-test-link", 16, new PluginMenuTemplatePermissionModel
        {
            ClaimName = "sync_test_claim", PermissionName = "Sync test permission", PermissionTypeName = "Sync test type"
        }));

        Assert.That(Run(menu), Is.EqualTo(1));

        var item = await BaseDbContext.MenuItems.AsNoTracking()
            .SingleAsync(x => x.E2EId == "backend-configuration-pn-sync-test-link");
        Assert.That(item.ParentId, Is.Null);
        Assert.That(item.Position, Is.GreaterThan(lastRootPosition));
        var claims = await BaseDbContext.MenuTemplatePermissions.AsNoTracking()
            .Where(x => x.MenuTemplate.E2EId == "backend-configuration-pn-sync-test-link")
            .Select(x => new { x.Permission.ClaimName, x.Permission.PermissionName, Type = x.Permission.PermissionType.Name })
            .ToListAsync();
        Assert.That(claims, Has.Count.EqualTo(1));
        Assert.That(claims[0].ClaimName, Is.EqualTo("sync_test_claim"));
        Assert.That(claims[0].PermissionName, Is.EqualTo("Sync test permission"));
        Assert.That(claims[0].Type, Is.EqualTo("Sync test type"));
    }

    /// <summary>
    /// Another process (or an earlier attempt of a retried execution) writes the same entry
    /// between the "is it missing" check and the transaction: the work must not add it again.
    /// </summary>
    [Test]
    public async Task ARowWrittenAfterTheMissingCheck_IsNotDuplicated_ForAMissingRootLink()
    {
        await InstallAsTheHostDoesAsync(Menu());
        var menu = Menu();
        menu.Add(Link("backend-configuration-pn-sync-test-link", 16));
        var service = new PluginMenuSyncService(BaseDbContext)
        {
            BeforeTransaction = () => new PluginMenuSyncService(BaseDbContext).Run(PluginId, menu)
        };

        service.Run(PluginId, menu);

        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == "backend-configuration-pn-sync-test-link"), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuTemplates.CountAsync(x => x.E2EId == "backend-configuration-pn-sync-test-link"), Is.EqualTo(1));
    }

    [Test]
    public async Task ARowWrittenAfterTheMissingCheck_IsNotDuplicated_ForAGroupAndItsChild()
    {
        await InstallAsTheHostDoesAsync(WithoutChemicals(Menu()));
        var service = new PluginMenuSyncService(BaseDbContext)
        {
            BeforeTransaction = () => new PluginMenuSyncService(BaseDbContext).Run(PluginId, Menu())
        };

        service.Run(PluginId, Menu());

        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == GroupE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == PermissionsE2EId), Is.EqualTo(1));
        Assert.That(await BaseDbContext.MenuTemplates.CountAsync(x => x.E2EId == PermissionsE2EId), Is.EqualTo(1));
    }

    /// <summary>Kemi and tail biting were seeded without an icon; the sync gives each group and each tail-biting page its glyph.</summary>
    [Test]
    public async Task ApplyDefaultIcons_GivesTheKemiGroupItsIcon_WhenItHasNone()
    {
        await InstallAsTheHostDoesAsync(Menu());

        Assert.That(ApplyIcons(), Is.EqualTo(10), "the Kemi group, the tail-biting group and its seven children, the notifications link");

        Assert.That(await IconOfTheGroupAsync(), Is.EqualTo("science"));
        Assert.That(await BaseDbContext.MenuItems.AsNoTracking().Where(x => x.E2EId == TailBiteE2EId)
            .Select(x => x.IconName).SingleAsync(), Is.EqualTo("pets"));
        await AssertTailBiteChildIconsAsync();
        Assert.That(ApplyIcons(), Is.EqualTo(0), "a second startup changes nothing");
    }

    /// <summary>A glyph an admin chose in the menu editor stays.</summary>
    [Test]
    public async Task ApplyDefaultIcons_KeepsAnIconTheAdminChose()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await BaseDbContext.MenuItems.Where(x => x.E2EId == GroupE2EId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IconName, "inventory_2"));

        Assert.That(ApplyIcons(), Is.EqualTo(9), "only the tail-biting group and its children, and the notifications link");

        Assert.That(await IconOfTheGroupAsync(), Is.EqualTo("inventory_2"));
    }

    /// <summary>The menu editor copies the group's E2EId onto its children; only the group gets the icon.</summary>
    [Test]
    public async Task ApplyDefaultIcons_LeavesAChildThatCarriesTheGroupE2EIdAlone()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await BaseDbContext.MenuItems.Where(x => x.E2EId == PermissionsE2EId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.E2EId, GroupE2EId));

        Assert.That(ApplyIcons(), Is.EqualTo(10), "the Kemi group, the tail-biting group with its children and the notifications link, not the Kemi child");

        var icons = await BaseDbContext.MenuItems.AsNoTracking().Where(x => x.E2EId == GroupE2EId)
            .Select(x => new { x.Type, x.IconName }).ToListAsync();
        Assert.That(icons.Single(x => x.Type == MenuItemTypeEnum.Dropdown).IconName, Is.EqualTo("science"));
        Assert.That(icons.Single(x => x.Type == MenuItemTypeEnum.Link).IconName, Is.Null);
    }

    [Test]
    public async Task ApplyDefaultIcons_DoesNothingWhileThePluginIsDisabled()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await BaseDbContext.EformPlugins.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Disabled));

        Assert.That(ApplyIcons(), Is.EqualTo(0));

        Assert.That(await IconOfTheGroupAsync(), Is.Null);
    }

    /// <summary>A tenant installed before the notification dashboard gets its link at the end of the root menu.</summary>
    [Test]
    public async Task ExistingTenantWithoutNotifications_GetsTheNotificationsLink()
    {
        await InstallAsTheHostDoesAsync(Menu().Where(x => x.E2EId != NotificationsE2EId).ToList());
        var lastRoot = await BaseDbContext.MenuItems.Where(x => x.ParentId == null).MaxAsync(x => x.Position);

        Assert.That(Run(Menu()), Is.EqualTo(1));

        var link = await BaseDbContext.MenuItems.AsNoTracking().Include(x => x.Translations)
            .SingleAsync(x => x.E2EId == NotificationsE2EId);
        Assert.That(link.Type, Is.EqualTo(MenuItemTypeEnum.Link));
        Assert.That(link.ParentId, Is.Null);
        Assert.That(link.Position, Is.EqualTo(lastRoot + 1));
        Assert.That(link.Link, Is.EqualTo("/plugins/backend-configuration-pn/notifications"));
        AssertNames(link.Translations.Select(t => (t.LocaleName, t.Name, t.Language)),
            "Notifikationer", "Notifications", "Benachrichtigungen", "Сповіщення");
        Assert.That(Run(Menu()), Is.EqualTo(0), "a second startup adds nothing");
    }

    /// <summary>
    /// First startup with the entry in the menu: the notifications link gets the admin group (the host shows a row
    /// without security groups to every user), and the run-once marker is written.
    /// </summary>
    [Test]
    public async Task ApplyAdminOnlyOnce_FirstRun_GivesTheLinkTheAdminGroup_AndSetsTheMarker()
    {
        await InstallAsTheHostDoesAsync(Menu());
        var adminGroupId = await AdminSecurityGroupIdAsync();

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(1));

        Assert.That(await GroupsOfTheNotificationsLinkAsync(), Is.EqualTo(new[] { adminGroupId }));
        Assert.That(await BaseDbContext.MenuItemSecurityGroups.CountAsync(), Is.EqualTo(1), "no other entry is touched");
        Assert.That(await MarkerCountAsync(), Is.EqualTo(1));
    }

    /// <summary>Once the marker is set, an admin who clears the group in the menu editor keeps that choice.</summary>
    [Test]
    public async Task ApplyAdminOnlyOnce_SecondRun_AfterTheGroupWasCleared_DoesNotApplyAgain()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await AdminSecurityGroupIdAsync();
        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(1));
        // What the menu editor does when the admin removes the group.
        await BaseDbContext.MenuItemSecurityGroups.ExecuteDeleteAsync();

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0));

        Assert.That(await GroupsOfTheNotificationsLinkAsync(), Is.Empty);
        Assert.That(await MarkerCountAsync(), Is.EqualTo(1), "the marker is written once");
    }

    /// <summary>A tenant without the admin group: nothing is applied, and the marker stops endless retries.</summary>
    [Test]
    public async Task ApplyAdminOnlyOnce_WithoutTheAdminGroup_SetsTheMarkerWithoutApplying()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await BaseDbContext.SecurityGroups.Where(x => x.Name == PluginMenuSyncService.AdminSecurityGroupName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Former admins"));

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0));

        Assert.That(await BaseDbContext.MenuItemSecurityGroups.CountAsync(), Is.Zero);
        Assert.That(await MarkerCountAsync(), Is.EqualTo(1));
        await AdminSecurityGroupIdAsync();
        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0), "not retried once the group appears");
        Assert.That(await BaseDbContext.MenuItemSecurityGroups.CountAsync(), Is.Zero);
    }

    /// <summary>A security group an admin chose before the first run stays; the run still counts as done.</summary>
    [Test]
    public async Task ApplyAdminOnlyOnce_KeepsASecurityGroupTheAdminChose()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await AdminSecurityGroupIdAsync();
        var linkId = await BaseDbContext.MenuItems.Where(x => x.E2EId == NotificationsE2EId).Select(x => x.Id).SingleAsync();
        var chosen = await AddSecurityGroupToAsync(linkId);

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0));

        Assert.That(await GroupsOfTheNotificationsLinkAsync(), Is.EqualTo(new[] { chosen }));
        Assert.That(await MarkerCountAsync(), Is.EqualTo(1));
    }

    /// <summary>
    /// Fresh install: the host adds the menu rows later in the first boot, so the first run finds none and writes no
    /// marker; the next startup applies the group.
    /// </summary>
    [Test]
    public async Task ApplyAdminOnlyOnce_BeforeTheHostAddedTheRows_WaitsForTheNextStartup()
    {
        await AdminSecurityGroupIdAsync();

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0));
        Assert.That(await MarkerCountAsync(), Is.Zero);

        await InstallAsTheHostDoesAsync(Menu());
        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(1));
        Assert.That(await MarkerCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task ApplyAdminOnlyOnce_DoesNothingWhileThePluginIsDisabled()
    {
        await InstallAsTheHostDoesAsync(Menu());
        await AdminSecurityGroupIdAsync();
        await BaseDbContext.EformPlugins.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Disabled));

        Assert.That(ApplyAdminOnlyOnce(), Is.EqualTo(0));
        Assert.That(await BaseDbContext.MenuItemSecurityGroups.CountAsync(), Is.Zero);
        Assert.That(await MarkerCountAsync(), Is.Zero);
    }

    /// <summary>Each test has its own marker name, so no marker row needs deleting between tests.</summary>
    private int ApplyAdminOnlyOnce() =>
        new PluginMenuSyncService(BaseDbContext).ApplyAdminOnlyOnce(PluginId,
            EformBackendConfigurationPlugin.AdminOnlyMenuE2EIds, BackendConfigurationPnDbContext!, _adminOnlyMarker);

    private async Task<int> MarkerCountAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PluginConfigurationValues.CountAsync(x => x.Name == _adminOnlyMarker);
    }

    private async Task<List<int>> GroupsOfTheNotificationsLinkAsync()
    {
        var linkId = await BaseDbContext.MenuItems.Where(x => x.E2EId == NotificationsE2EId).Select(x => x.Id).SingleAsync();
        return await BaseDbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == linkId)
            .Select(x => x.SecurityGroupId).ToListAsync();
    }

    /// <summary>The host's built-in admin group; created when this fixture's database has none yet.</summary>
    private async Task<int> AdminSecurityGroupIdAsync()
    {
        var existing = await BaseDbContext.SecurityGroups.Where(x => x.Name == PluginMenuSyncService.AdminSecurityGroupName)
            .OrderBy(x => x.Id).Select(x => (int?)x.Id).FirstOrDefaultAsync();
        if (existing is { } id)
        {
            return id;
        }

        var group = new SecurityGroup { Name = PluginMenuSyncService.AdminSecurityGroupName };
        BaseDbContext.SecurityGroups.Add(group);
        await BaseDbContext.SaveChangesAsync();
        BaseDbContext.ChangeTracker.Clear();
        return group.Id;
    }

    /// <summary>A fresh install gets the Halebid group from the host with its seven pages; the sync only adds the icons.</summary>
    [Test]
    public async Task FreshInstall_HasTheTailBiteGroupWithSevenChildren_AndTheSyncGivesThemTheirIcons()
    {
        await InstallAsTheHostDoesAsync(Menu());

        Assert.That(Run(Menu()), Is.EqualTo(0), "the host loaded every template");
        var group = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == TailBiteE2EId);
        Assert.That(group.Type, Is.EqualTo(MenuItemTypeEnum.Dropdown));
        Assert.That(group.ParentId, Is.Null);
        await AssertTailBiteChildrenAsync(group.Id);

        ApplyIcons();
        await AssertTailBiteChildIconsAsync();
        Assert.That(await BaseDbContext.MenuItems.AsNoTracking().Where(x => x.Id == group.Id).Select(x => x.IconName).SingleAsync(),
            Is.EqualTo("pets"));
    }

    /// <summary>
    /// A tenant installed before the Halebid group has the single "Tail biting" link (with its template). The next
    /// startup turns that row into the group in place (same row, place, icon and security groups) and adds the seven
    /// pages under it, each visible to the security groups that saw the old link; the icons follow. A second startup
    /// changes nothing.
    /// </summary>
    [Test]
    public async Task ExistingTenantWithTheOldTailBiteLink_GetsItTurnedIntoTheGroupWithItsSevenChildren()
    {
        await InstallAsTheHostDoesAsync(WithTheOldTailBiteLink(Menu()));
        ApplyIcons();
        var old = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == TailBiteE2EId);
        Assert.That(old.Type, Is.EqualTo(MenuItemTypeEnum.Link), "arrange: the old single link");
        Assert.That(old.IconName, Is.EqualTo("pets"), "arrange: the icon the earlier sync gave it");
        var securityGroupId = await AddSecurityGroupToAsync(old.Id);

        Assert.That(Run(Menu()), Is.EqualTo(8), "the converted group and its seven children");

        var group = await BaseDbContext.MenuItems.AsNoTracking().Include(x => x.Translations)
            .SingleAsync(x => x.E2EId == TailBiteE2EId);
        Assert.That(group.Id, Is.EqualTo(old.Id), "the old row is turned into the group, not duplicated");
        Assert.That(group.Type, Is.EqualTo(MenuItemTypeEnum.Dropdown));
        Assert.That(group.Name, Is.EqualTo("Dropdown"));
        Assert.That(group.Link, Is.EqualTo(""));
        Assert.That(group.MenuTemplateId, Is.Null);
        Assert.That(group.ParentId, Is.EqualTo(old.ParentId));
        Assert.That(group.Position, Is.EqualTo(old.Position), "the entry keeps its place in the menu");
        Assert.That(group.IconName, Is.EqualTo("pets"));
        AssertNames(group.Translations.Select(t => (t.LocaleName, t.Name, t.Language)),
            "Halebid", "Tail biting", "Schwanzbeißen", "Кусання хвостів");
        await AssertTailBiteChildrenAsync(group.Id);
        foreach (var e2eId in TailBiteChildren.Select(c => c.E2EId))
        {
            var childId = await BaseDbContext.MenuItems.Where(x => x.E2EId == e2eId).Select(x => x.Id).SingleAsync();
            Assert.That(await BaseDbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == childId)
                .Select(x => x.SecurityGroupId).ToListAsync(), Is.EqualTo(new[] { securityGroupId }),
                $"{e2eId} is visible to whoever saw the old link");
        }

        Assert.That(ApplyIcons(), Is.EqualTo(7), "the seven children; the group keeps its icon");
        await AssertTailBiteChildIconsAsync();

        var afterFirst = await SnapshotAsync();
        Assert.That(Run(Menu()), Is.EqualTo(0), "a second startup adds nothing");
        Assert.That(ApplyIcons(), Is.EqualTo(0));
        Assert.That(await SnapshotAsync(), Is.EqualTo(afterFirst));
        Assert.That(await BaseDbContext.MenuItems.CountAsync(x => x.E2EId == TailBiteE2EId), Is.EqualTo(1));
    }

    /// <summary>The admin deleted the old "Tail biting" link in the menu editor (its template stays): the group is not brought back.</summary>
    [Test]
    public async Task TheOldTailBiteLinkDeletedInTheMenuEditor_IsNotRecreatedAsTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithTheOldTailBiteLink(Menu()));
        var old = await BaseDbContext.MenuItems.SingleAsync(x => x.E2EId == TailBiteE2EId);
        await BaseDbContext.MenuItemTranslations.Where(x => x.MenuItemId == old.Id).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == old.Id).ExecuteDeleteAsync();
        BaseDbContext.ChangeTracker.Clear();
        var afterDelete = await SnapshotAsync();

        Assert.That(Run(Menu()), Is.EqualTo(0));

        Assert.That(await SnapshotAsync(), Is.EqualTo(afterDelete));
        Assert.That(await BaseDbContext.MenuItems.AnyAsync(x => x.E2EId.StartsWith(TailBiteE2EId)), Is.False);
    }

    /// <summary>A link an admin made in the menu editor that only shares the E2EId (no plugin template) is left alone.</summary>
    [Test]
    public async Task AnAdminMadeLinkWithTheTailBiteE2EId_IsNotTurnedIntoTheGroup()
    {
        await InstallAsTheHostDoesAsync(WithTheOldTailBiteLink(Menu()));
        var old = await BaseDbContext.MenuItems.SingleAsync(x => x.E2EId == TailBiteE2EId);
        await BaseDbContext.MenuItems.Where(x => x.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MenuTemplateId, (int?)null));
        BaseDbContext.ChangeTracker.Clear();

        Run(Menu());

        var row = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.Id == old.Id);
        Assert.That(row.Type, Is.EqualTo(MenuItemTypeEnum.Link), "not the plugin's row: never converted");
        Assert.That(row.Link, Is.EqualTo("/plugins/backend-configuration-pn/tail-bite"));
    }

    private int ApplyIcons() =>
        new PluginMenuSyncService(BaseDbContext).ApplyDefaultIcons(PluginId, EformBackendConfigurationPlugin.DefaultMenuIcons);

    private Task<string> IconOfTheGroupAsync() =>
        BaseDbContext.MenuItems.AsNoTracking().Where(x => x.E2EId == GroupE2EId && x.Type == MenuItemTypeEnum.Dropdown)
            .Select(x => x.IconName).SingleAsync();

    private int Run(IReadOnlyList<PluginMenuItemModel> menu) => new PluginMenuSyncService(BaseDbContext).Run(PluginId, menu);

    private static List<PluginMenuItemModel> Menu() => new EformBackendConfigurationPlugin().GetNavigationMenu(null!);

    /// <summary>The seven Halebid pages in menu order: E2EId, path, Danish, English, German, Ukrainian name, icon.</summary>
    private static readonly (string E2EId, string Path, string Danish, string English, string German, string Ukrainian, string Icon)[] TailBiteChildren =
    [
        ($"{TailBiteE2EId}-overview", "overview", "Overblik", "Overview", "Überblick", "Огляд", "dashboard"),
        ($"{TailBiteE2EId}-outbreaks", "outbreaks", "Udbrud", "Outbreaks", "Ausbrüche", "Спалахи", "warning"),
        ($"{TailBiteE2EId}-registrations", "registrations", "Registreringer", "Registrations", "Registrierungen", "Реєстрації", "list_alt"),
        ($"{TailBiteE2EId}-locations", "locations", "Lokationer og QR", "Locations and QR", "Standorte und QR", "Локації та QR", "qr_code_2"),
        ($"{TailBiteE2EId}-rules", "rules", "Udbrudsregler", "Outbreak rules", "Ausbruchsregeln", "Правила спалахів", "rule"),
        ($"{TailBiteE2EId}-action-types", "action-types", "Handlingstyper", "Action types", "Maßnahmenarten", "Типи дій", "checklist_rtl"),
        ($"{TailBiteE2EId}-reports", "reports", "Rapporter", "Reports", "Berichte", "Звіти", "bar_chart"),
    ];

    /// <summary>
    /// The plugin's menu as it was before the Halebid group: one "Tail biting" link with its own template, at the
    /// group's position. What a tenant installed before the group has.
    /// </summary>
    private static List<PluginMenuItemModel> WithTheOldTailBiteLink(List<PluginMenuItemModel> menu)
    {
        const string link = "/plugins/backend-configuration-pn/tail-bite";
        var index = menu.FindIndex(x => x.E2EId == TailBiteE2EId);
        var group = menu[index];
        List<PluginMenuTranslationModel> Names() => group.Translations
            .Select(t => new PluginMenuTranslationModel { LocaleName = t.LocaleName, Name = t.Name, Language = t.Language }).ToList();
        menu[index] = new PluginMenuItemModel
        {
            Name = "Tail biting", E2EId = TailBiteE2EId, Link = link, Type = MenuItemTypeEnum.Link, Position = group.Position,
            MenuTemplate = new PluginMenuTemplateModel
            {
                Name = "Tail biting", E2EId = TailBiteE2EId, DefaultLink = link, Permissions = [], Translations = Names()
            },
            Translations = Names()
        };
        return menu;
    }

    /// <summary>The group holds exactly the seven pages, in order, each a link with its own template and the four names.</summary>
    private async Task AssertTailBiteChildrenAsync(int groupId)
    {
        var children = await BaseDbContext.MenuItems.AsNoTracking().Include(x => x.Translations)
            .Where(x => x.ParentId == groupId).OrderBy(x => x.Position).ThenBy(x => x.Id).ToListAsync();
        Assert.That(children.Select(x => x.E2EId), Is.EqualTo(TailBiteChildren.Select(c => c.E2EId)));
        Assert.That(children.Select(x => x.Position), Is.EqualTo(Enumerable.Range(0, TailBiteChildren.Length)));
        foreach (var (child, expected) in children.Zip(TailBiteChildren))
        {
            Assert.That(child.Type, Is.EqualTo(MenuItemTypeEnum.Link));
            Assert.That(child.Link, Is.EqualTo($"/plugins/backend-configuration-pn/tail-bite/{expected.Path}"));
            Assert.That(child.IsInternalLink, Is.True);
            AssertNames(child.Translations.Select(t => (t.LocaleName, t.Name, t.Language)),
                expected.Danish, expected.English, expected.German, expected.Ukrainian);
            var template = await BaseDbContext.MenuTemplates.AsNoTracking().SingleAsync(x => x.E2EId == expected.E2EId);
            Assert.That(child.MenuTemplateId, Is.EqualTo(template.Id));
            Assert.That(template.EformPluginId, Is.EqualTo(_pluginRowId));
            Assert.That(template.DefaultLink, Is.EqualTo(child.Link));
        }
    }

    private async Task AssertTailBiteChildIconsAsync()
    {
        foreach (var child in TailBiteChildren)
        {
            Assert.That(await BaseDbContext.MenuItems.AsNoTracking().Where(x => x.E2EId == child.E2EId)
                .Select(x => x.IconName).SingleAsync(), Is.EqualTo(child.Icon), child.E2EId);
        }
    }

    /// <summary>Gives the menu row a security group (as the menu editor does) and returns the group's id.</summary>
    private async Task<int> AddSecurityGroupToAsync(int menuItemId)
    {
        var securityGroup = new SecurityGroup { Name = $"Svinemestre {Guid.NewGuid():N}" };
        BaseDbContext.SecurityGroups.Add(securityGroup);
        await BaseDbContext.SaveChangesAsync();
        BaseDbContext.MenuItemSecurityGroups.Add(new MenuItemSecurityGroup { MenuItemId = menuItemId, SecurityGroupId = securityGroup.Id });
        await BaseDbContext.SaveChangesAsync();
        BaseDbContext.ChangeTracker.Clear();
        return securityGroup.Id;
    }

    /// <summary>The plugin's menu as it was before the Kemi group: what an existing tenant has.</summary>
    private static List<PluginMenuItemModel> WithoutChemicals(List<PluginMenuItemModel> menu) =>
        menu.Where(x => x.E2EId != GroupE2EId).ToList();

    /// <summary>
    /// The plugin's menu with some Kemi screens not shipped yet, e.g. what an E1 tenant (Rettigheder only) or an
    /// E2 tenant (Rettigheder and Indstillinger) has.
    /// </summary>
    private static List<PluginMenuItemModel> WithoutChildren(List<PluginMenuItemModel> menu, params string[] e2eIds)
    {
        menu.Single(x => x.E2EId == GroupE2EId).ChildItems.RemoveAll(c => e2eIds.Contains(c.E2EId));
        return menu;
    }

    /// <summary>A future release that adds a second Kemi screen.</summary>
    private static List<PluginMenuItemModel> MenuWithLaterChild()
    {
        var menu = Menu();
        menu.Single(x => x.E2EId == GroupE2EId).ChildItems.Add(Link(LaterChildE2EId, 9));
        return menu;
    }

    private static PluginMenuItemModel Link(string e2eId, int position, params PluginMenuTemplatePermissionModel[] permissions)
    {
        var link = $"/plugins/backend-configuration-pn/{e2eId}";
        return new PluginMenuItemModel
        {
            Name = e2eId, E2EId = e2eId, Link = link, Type = MenuItemTypeEnum.Link, Position = position,
            MenuTemplate = new PluginMenuTemplateModel
            {
                Name = e2eId, E2EId = e2eId, DefaultLink = link, Permissions = [.. permissions],
                Translations = [new() { LocaleName = LocaleNames.English, Name = e2eId, Language = LanguageNames.English }]
            },
            Translations = [new() { LocaleName = LocaleNames.English, Name = e2eId, Language = LanguageNames.English }]
        };
    }

    private static void AssertNames(IEnumerable<(string LocaleName, string Name, string Language)> rows,
        string danish, string english, string german, string ukrainian)
    {
        var byLocale = rows.ToList();
        Assert.That(byLocale, Has.Count.EqualTo(4));
        Assert.That(byLocale.Single(r => r.LocaleName == LocaleNames.Danish), Is.EqualTo((LocaleNames.Danish, danish, LanguageNames.Danish)));
        Assert.That(byLocale.Single(r => r.LocaleName == LocaleNames.English), Is.EqualTo((LocaleNames.English, english, LanguageNames.English)));
        Assert.That(byLocale.Single(r => r.LocaleName == LocaleNames.German), Is.EqualTo((LocaleNames.German, german, LanguageNames.German)));
        Assert.That(byLocale.Single(r => r.LocaleName == LocaleNames.Ukrainian), Is.EqualTo((LocaleNames.Ukrainian, ukrainian, LanguageNames.Ukrainian)));
    }

    /// <summary>
    /// A Kemi child as the sync writes it: a link to its own screen under the group, internal, at its position,
    /// named in the four menu languages, with a template of the plugin that carries the same link and no permissions.
    /// </summary>
    private async Task AssertLinkChildAsync(string e2eId, string screen, int position,
        string danish, string english, string german, string ukrainian)
    {
        var group = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == GroupE2EId);
        var child = await BaseDbContext.MenuItems.AsNoTracking()
            .Include(x => x.Translations).SingleAsync(x => x.E2EId == e2eId);
        Assert.That(child.ParentId, Is.EqualTo(group.Id));
        Assert.That(child.Type, Is.EqualTo(MenuItemTypeEnum.Link));
        Assert.That(child.Link, Is.EqualTo($"/plugins/backend-configuration-pn/chemicals/{screen}"));
        Assert.That(child.Position, Is.EqualTo(position));
        Assert.That(child.IsInternalLink, Is.True, "PluginMenuItemModel.IsInternalLink defaults to false; copying it would open Kemi in a new tab");
        AssertNames(child.Translations.Select(t => (t.LocaleName, t.Name, t.Language)), danish, english, german, ukrainian);

        var template = await BaseDbContext.MenuTemplates.AsNoTracking()
            .Include(x => x.Translations).Include(x => x.MenuTemplatePermissions)
            .SingleAsync(x => x.E2EId == e2eId);
        Assert.That(child.MenuTemplateId, Is.EqualTo(template.Id));
        Assert.That(template.EformPluginId, Is.EqualTo(_pluginRowId));
        Assert.That(template.DefaultLink, Is.EqualTo(child.Link));
        Assert.That(template.MenuTemplatePermissions, Is.Empty);
        AssertNames(template.Translations.Select(t => (t.LocaleName, t.Name, t.Language)), danish, english, german, ukrainian);
    }

    /// <summary>The group's children in menu order (position, then id as the host breaks ties).</summary>
    private async Task<List<(string E2EId, int Position)>> ChildrenOfTheGroupAsync()
    {
        var group = await BaseDbContext.MenuItems.AsNoTracking().SingleAsync(x => x.E2EId == GroupE2EId);
        var children = await BaseDbContext.MenuItems.AsNoTracking()
            .Where(x => x.ParentId == group.Id).OrderBy(x => x.Position).ThenBy(x => x.Id)
            .Select(x => new { x.E2EId, x.Position }).ToListAsync();
        return children.Select(x => (x.E2EId, x.Position)).ToList();
    }

    /// <summary>The group shows exactly these children in this order, with no tie left for the host to break by id.</summary>
    private async Task AssertChildOrderAsync(params string[] expected)
    {
        var children = await ChildrenOfTheGroupAsync();
        Assert.That(children.Select(x => x.E2EId), Is.EqualTo(expected));
        Assert.That(children.Select(x => x.Position), Is.Unique, "no tie left for the host to break by id");
    }

    /// <summary>What the menu editor's save does to positions: sets the given children's positions.</summary>
    private async Task RenumberAsync(params (string E2EId, int Position)[] rows)
    {
        foreach (var (e2eId, position) in rows)
        {
            await BaseDbContext.MenuItems.Where(x => x.E2EId == e2eId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Position, position));
        }
    }

    /// <summary>What the admin's "delete" in the menu editor leaves: the Kemi rows gone, every template kept.</summary>
    private async Task DeleteTheKemiMenuItemsAsync()
    {
        var group = await BaseDbContext.MenuItems.SingleAsync(x => x.E2EId == GroupE2EId);
        var ids = await BaseDbContext.MenuItems.Where(x => x.Id == group.Id || x.ParentId == group.Id)
            .Select(x => x.Id).ToListAsync();
        await BaseDbContext.MenuItemTranslations.Where(x => ids.Contains(x.MenuItemId)).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.ParentId == group.Id).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == group.Id).ExecuteDeleteAsync();
        BaseDbContext.ChangeTracker.Clear();
    }

    private async Task<(int Items, int ItemTranslations, int Templates, int TemplateTranslations, int TemplatePermissions)> SnapshotAsync() =>
    (
        await BaseDbContext.MenuItems.CountAsync(),
        await BaseDbContext.MenuItemTranslations.CountAsync(),
        await BaseDbContext.MenuTemplates.CountAsync(),
        await BaseDbContext.MenuTemplateTranslations.CountAsync(),
        await BaseDbContext.MenuTemplatePermissions.CountAsync()
    );

    /// <summary>
    /// The host's install path (eFormAPI.Web PluginMenuItemsLoader: SimpleLinkLoader and
    /// IsNotSimpleLinkLoader), reduced to the rows the sync reads. Used to build the
    /// "fresh install" and "existing tenant" states the sync starts from.
    /// </summary>
    private async Task InstallAsTheHostDoesAsync(List<PluginMenuItemModel> menu)
    {
        foreach (var item in menu.OrderBy(x => x.Position))
        {
            var rootPosition = await BaseDbContext.MenuItems.Where(x => x.ParentId == null).MaxAsync(x => x.Position)
                               + item.Position + 1;
            if (item.Type == MenuItemTypeEnum.Link)
            {
                await AddHostLinkAsync(item, null, rootPosition);
                continue;
            }

            var group = new MenuItem
            {
                Name = "Dropdown", E2EId = item.E2EId, Link = item.Link, Type = item.Type, Position = rootPosition,
                Translations = item.Translations
                    .Select(t => new MenuItemTranslation { Name = t.Name, LocaleName = t.LocaleName, Language = t.Language })
                    .ToList()
            };
            BaseDbContext.MenuItems.Add(group);
            await BaseDbContext.SaveChangesAsync();
            foreach (var child in item.ChildItems)
            {
                await AddHostLinkAsync(child, group.Id, child.Position);
            }
        }

        BaseDbContext.ChangeTracker.Clear();
    }

    private async Task AddHostLinkAsync(PluginMenuItemModel item, int? parentId, int position)
    {
        var template = new MenuTemplate
        {
            Name = item.MenuTemplate.Name, E2EId = item.MenuTemplate.E2EId, DefaultLink = item.MenuTemplate.DefaultLink,
            EformPluginId = _pluginRowId,
            Translations = item.MenuTemplate.Translations
                .Select(t => new MenuTemplateTranslation { Name = t.Name, LocaleName = t.LocaleName, Language = t.Language })
                .ToList()
        };
        BaseDbContext.MenuTemplates.Add(template);
        BaseDbContext.MenuItems.Add(new MenuItem
        {
            Name = item.Name, E2EId = item.E2EId, Link = item.Link, Type = item.Type, Position = position,
            MenuTemplate = template, ParentId = parentId,
            Translations = item.Translations
                .Select(t => new MenuItemTranslation { Name = t.Name, LocaleName = t.LocaleName, Language = t.Language })
                .ToList()
        });
        await BaseDbContext.SaveChangesAsync();
    }
}
