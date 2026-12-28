namespace BackendConfiguration.Pn.Integration.Test;

using System.Data.Common;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// A tenant that has the plugin installed with today's menu (as the host installs it), no compliance module flag row,
/// and the host's "eForm admins" security group. Each fixture owns its MariaDB container, so the menu tables and the
/// flag row are the fixture's alone; every test starts from the same state.
/// </summary>
public abstract class ComplianceModuleTestBase : TestBaseSetup
{
    protected const string PluginId = "eform-backend-configuration-plugin";
    /// <summary>The module's first menu entry, "Egenkontrol" (M1 replaced the single "Compliance (ny)" link).</summary>
    protected const string E2EId = "backend-configuration-pn-compliance-egenkontrol";
    protected const string AdminGroupName = "eForm admins";
    private const string RenamedAdminGroupName = "eForm admins (renamed by a test)";

    // eFormAPI.Web.Hosting.Enums.PluginStatus.Enabled lives in the host, which the tests cannot reference.
    private const int Enabled = 2;

    protected int PluginRowId;

    /// <summary>The plugin database's connection string, as the host hands it to SeedDatabase.</summary>
    protected string PluginConnectionString => ConnectionStringFor("420_eform-backend-configuration-plugin");

    [SetUp]
    public async Task ResetTenant()
    {
        await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Where(x => x.Name == ComplianceModuleSwitch.SettingName).ExecuteDeleteAsync();

        await BaseDbContext.MenuItemSecurityGroups.ExecuteDeleteAsync();
        await BaseDbContext.MenuItemTranslations.ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.ParentId != null).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplateTranslations.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplatePermissions.ExecuteDeleteAsync();
        await BaseDbContext.MenuTemplates.ExecuteDeleteAsync();
        await BaseDbContext.EformPlugins.ExecuteDeleteAsync();
        await BaseDbContext.SecurityGroups.Where(x => x.Name == RenamedAdminGroupName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, AdminGroupName));
        Assert.That(await BaseDbContext.SecurityGroups.AnyAsync(x => x.Name == AdminGroupName), Is.True,
            "arrange: the host seeds the admin group");

        // SeedDatabase gives the "user" role plugin permissions; the host creates the role at setup.
        if (!await BaseDbContext.Roles.AnyAsync(x => x.Name == EformRole.User))
        {
            BaseDbContext.Roles.Add(new EformRole { Name = EformRole.User, NormalizedName = "USER" });
        }

        BaseDbContext.MenuItems.Add(new MenuItem
        {
            Name = "Core entry", E2EId = "core-entry", Link = "/core", Type = MenuItemTypeEnum.Link, Position = 3
        });
        var plugin = new EformPlugin { PluginId = PluginId, ConnectionString = "test", Status = Enabled };
        BaseDbContext.EformPlugins.Add(plugin);
        await BaseDbContext.SaveChangesAsync();
        PluginRowId = plugin.Id;
        BaseDbContext.ChangeTracker.Clear();

        await InstallAsTheHostDoesAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(false));
    }

    protected static List<PluginMenuItemModel> TodaysMenu() => new EformBackendConfigurationPlugin().BuildNavigationMenu(false);

    protected Task RenameAdminGroupAsync() =>
        BaseDbContext.SecurityGroups.Where(x => x.Name == AdminGroupName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, RenamedAdminGroupName));

    /// <summary>The switch service as a request gets it: its own contexts, optionally with command interceptors.</summary>
    protected ComplianceModuleSwitchService CreateService(
        IEnumerable<IComplianceModuleActivationStep>? steps = null,
        IInterceptor? pluginInterceptor = null,
        IInterceptor? baseInterceptor = null) =>
        new(CreatePluginContext(pluginInterceptor), CreateBaseContext(baseInterceptor), steps ?? []);

    protected BackendConfigurationPnDbContext CreatePluginContext(IInterceptor? interceptor = null) =>
        interceptor == null
            ? CreateFreshBackendConfigurationDbContext()
            : new BackendConfigurationPnDbContext(Options<BackendConfigurationPnDbContext>(PluginConnectionString, interceptor));

    protected BaseDbContext CreateBaseContext(IInterceptor? interceptor = null) =>
        interceptor == null
            ? CreateFreshBaseDbContext()
            : new BaseDbContext(Options<BaseDbContext>(ConnectionStringFor("420_Angular"), interceptor));

    private static DbContextOptions<T> Options<T>(string connectionString, IInterceptor interceptor) where T : DbContext =>
        new DbContextOptionsBuilder<T>()
            .UseMySql(connectionString, new MariaDbServerVersion(ServerVersion.AutoDetect(connectionString)),
                o => o.EnableRetryOnFailure())
            .AddInterceptors(interceptor)
            .Options;

    /// <summary>The plugin's startup seed, as the host runs it at every boot.</summary>
    protected void RunSeedDatabase() => new EformBackendConfigurationPlugin().SeedDatabase(PluginConnectionString);

    /// <summary>
    /// The host's startup template pass (eFormAPI.Web PluginsManagementService): when the plugin's listed templates
    /// and the tenant's differ in number, every listed template the tenant does not have is added, without a menu
    /// item. The menu it is given is the plugin's GetNavigationMenu.
    /// </summary>
    protected async Task HostMenuTemplatePassAsync(List<PluginMenuItemModel> pluginMenu)
    {
        await using var db = CreateFreshBaseDbContext();
        var listed = pluginMenu.OrderBy(x => x.Position)
            .SelectMany(x => x.Type == MenuItemTypeEnum.Link
                ? [x.MenuTemplate]
                : x.Type == MenuItemTypeEnum.Dropdown
                    ? x.ChildItems.Where(c => c.Type == MenuItemTypeEnum.Link).Select(c => c.MenuTemplate)
                    : [])
            .ToList();
        var existing = await db.MenuTemplates.Where(x => x.EformPluginId == PluginRowId).ToListAsync();
        if (existing.Count == 0 || listed.Count == existing.Count)
        {
            return;
        }

        foreach (var template in listed.Where(t => existing.All(e => e.E2EId != t.E2EId)))
        {
            db.MenuTemplates.Add(new MenuTemplate
            {
                Name = template.Name, E2EId = template.E2EId, DefaultLink = template.DefaultLink,
                EformPluginId = PluginRowId
            });
            await db.SaveChangesAsync();
        }
    }

    protected async Task<int> FlagRowCountAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PluginConfigurationValues.CountAsync(x => x.Name == ComplianceModuleSwitch.SettingName);
    }

    protected async Task<bool> IsOnAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await ComplianceModuleSwitch.IsEnabledAsync(db);
    }

    protected async Task<List<MenuItem>> EntryItemsAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        return await db.MenuItems.AsNoTracking()
            .Include(x => x.MenuItemSecurityGroups).ThenInclude(x => x.SecurityGroup)
            .Include(x => x.Translations)
            .Where(x => x.E2EId == E2EId)
            .ToListAsync();
    }

    protected async Task<int> EntryTemplateCountAsync()
    {
        await using var db = CreateFreshBaseDbContext();
        return await db.MenuTemplates.CountAsync(x => x.E2EId == E2EId);
    }

    /// <summary>The host's install path (PluginMenuItemsLoader), as in PluginMenuSyncServiceTests.</summary>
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
            EformPluginId = PluginRowId,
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

    /// <summary>Throws on the first <paramref name="times"/> commands whose SQL contains every one of <paramref name="fragments"/>.</summary>
    protected sealed class FailingCommands(int times, params string[] fragments) : DbCommandInterceptor
    {
        private int _left = times;

        public int Failed { get; private set; }

        private void MaybeFail(DbCommand command)
        {
            if (_left > 0 && fragments.All(f => command.CommandText.Contains(f, StringComparison.Ordinal)))
            {
                _left--;
                Failed++;
                throw new InvalidOperationException($"Test failure on: {command.CommandText}");
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            MaybeFail(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            MaybeFail(command);
            return ValueTask.FromResult(result);
        }
    }
}
