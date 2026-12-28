namespace BackendConfiguration.Pn.Integration.Test;

using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;

/// <summary>
/// M2: while the compliance module is on, the old entries it covers (Medarbejdere, Ejendomme, Compliance) stay where
/// they are, with their pages and security groups, and their names get " (gammel)" (en " (old)", de " (alt)",
/// uk " (старе)"). Off gives back the exact names from before; a name an admin edited while on keeps the edit, minus
/// the suffix. Never a second suffix, also not from the startup sync.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleLegacyNamesTests : ComplianceModuleTestBase
{
    private const string Workers = "backend-configuration-pn-property-workers";
    private const string Properties = "backend-configuration-pn-properties";
    private const string Report = "backend-configuration-pn-compliance-report";
    private static readonly string[] Covered = [Workers, Properties, Report];

    private static readonly Dictionary<string, string> Suffix = new()
    {
        [LocaleNames.Danish] = " (gammel)",
        [LocaleNames.English] = " (old)",
        [LocaleNames.German] = " (alt)",
        [LocaleNames.Ukrainian] = " (старе)"
    };

    /// <summary>Every row of the menu that is not the module's own: E2EId, parent, position, icon, groups and names.</summary>
    private async Task<List<string>> OtherRowsAsync(bool withNames = true)
    {
        await using var db = CreateFreshBaseDbContext();
        var own = EformBackendConfigurationPlugin.ComplianceModuleMenuE2EIds();
        var rows = await db.MenuItems.AsNoTracking().Include(x => x.Translations).Include(x => x.MenuItemSecurityGroups)
            .Where(x => !own.Contains(x.E2EId)).OrderBy(x => x.Id).ToListAsync();
        return rows.Select(x => $"{x.Id} {x.E2EId} parent={x.ParentId} pos={x.Position} icon={x.IconName} groups="
                                + string.Join(",", x.MenuItemSecurityGroups.Select(g => g.SecurityGroupId).Order())
                                + (withNames
                                    ? " " + string.Join("|", x.Translations.OrderBy(t => t.LocaleName).Select(t => $"{t.LocaleName}={t.Name}"))
                                    : ""))
            .ToList();
    }

    private async Task<Dictionary<string, string>> NamesAsync(string e2eId)
    {
        await using var db = CreateFreshBaseDbContext();
        return await db.MenuItemTranslations.AsNoTracking().Where(t => t.MenuItem.E2EId == e2eId)
            .ToDictionaryAsync(t => t.LocaleName, t => t.Name);
    }

    private async Task SetNameAsync(string e2eId, string locale, string name)
    {
        await using var db = CreateFreshBaseDbContext();
        await db.MenuItemTranslations.Where(t => t.MenuItem.E2EId == e2eId && t.LocaleName == locale)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, name));
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> CoveredNamesAsync()
    {
        var names = new Dictionary<string, Dictionary<string, string>>();
        foreach (var e2eId in Covered)
        {
            names[e2eId] = await NamesAsync(e2eId);
        }

        return names;
    }

    private static Dictionary<string, string> WithSuffix(Dictionary<string, string> names) =>
        names.ToDictionary(x => x.Key, x => Suffix.TryGetValue(x.Key, out var s) && x.Value != "" ? x.Value + s : x.Value);

    [Test]
    public async Task On_AddsTheSuffixInEveryLanguage_AndChangesNothingElse()
    {
        var before = await CoveredNamesAsync();
        var adhoc = await NamesAsync("backend-configuration-pn-adhoc");
        var others = await OtherRowsAsync(withNames: false);
        Assert.That(before[Workers][LocaleNames.Danish], Is.EqualTo("Medarbejdere"), "arrange: today's name");

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);

        foreach (var e2eId in Covered)
        {
            Assert.That(await NamesAsync(e2eId), Is.EqualTo(WithSuffix(before[e2eId])), e2eId);
        }

        Assert.That((await NamesAsync(Workers))[LocaleNames.Danish], Is.EqualTo("Medarbejdere (gammel)"));
        Assert.That((await NamesAsync(Report))[LocaleNames.Ukrainian], Does.EndWith(" (старе)"));
        Assert.That(await OtherRowsAsync(withNames: false), Is.EqualTo(others), "positions, parents, icons, groups unchanged");
        Assert.That(await NamesAsync("backend-configuration-pn-adhoc"), Is.EqualTo(adhoc), "an entry not covered keeps its name");
    }

    [Test]
    public async Task OnTwice_AndStartup_NeverDoubleTheSuffix()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        var once = await CoveredNamesAsync();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        RunSeedDatabase();

        foreach (var e2eId in Covered)
        {
            Assert.That(await NamesAsync(e2eId), Is.EqualTo(once[e2eId]), e2eId);
        }

        Assert.That((await NamesAsync(Properties))[LocaleNames.Danish], Is.EqualTo("Ejendomme (gammel)"));
    }

    [Test]
    public async Task Off_RestoresTheExactMenu_ACustomerRenameIncluded()
    {
        await SetNameAsync(Workers, LocaleNames.Danish, "Folk på gården");
        var before = await OtherRowsAsync();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That((await NamesAsync(Workers))[LocaleNames.Danish], Is.EqualTo("Folk på gården (gammel)"));
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);

        Assert.That(await OtherRowsAsync(), Is.EqualTo(before));
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True, "off twice");
        Assert.That(await OtherRowsAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task AnEditMadeWhileOn_IsKept_WithoutTheSuffix()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        await SetNameAsync(Properties, LocaleNames.Danish, "Gårde (gammel)");
        await SetNameAsync(Workers, LocaleNames.Danish, "Personale");

        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);

        Assert.That((await NamesAsync(Properties))[LocaleNames.Danish], Is.EqualTo("Gårde"));
        Assert.That((await NamesAsync(Workers))[LocaleNames.Danish], Is.EqualTo("Personale"), "nothing to take off");
    }

    [Test]
    public async Task AnEmptyName_StaysEmpty()
    {
        await SetNameAsync(Report, LocaleNames.German, "");

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That((await NamesAsync(Report))[LocaleNames.German], Is.EqualTo(""));
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);
        Assert.That((await NamesAsync(Report))[LocaleNames.German], Is.EqualTo(""));
    }

    [Test]
    public async Task AnEntryMovedIntoAGroup_WithTheGroupsE2EId_IsFoundByItsTemplate()
    {
        // As on a tenant where Ejendomme was moved into Admin: the menu editor gives it the group's E2EId.
        var group = new MenuItem { Name = "Dropdown", E2EId = "admin-group", Link = "", Type = MenuItemTypeEnum.Dropdown,
            Position = 1, Translations = [new MenuItemTranslation { Name = "Admin", LocaleName = LocaleNames.Danish, Language = "Dansk" }] };
        BaseDbContext.MenuItems.Add(group);
        await BaseDbContext.SaveChangesAsync();
        await BaseDbContext.MenuItems.Where(x => x.E2EId == Properties)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentId, group.Id).SetProperty(x => x.E2EId, "admin-group"));
        BaseDbContext.ChangeTracker.Clear();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Task<string> MovedNameAsync() => BaseDbContext.MenuItemTranslations.AsNoTracking()
            .Where(t => t.MenuItem.MenuTemplate!.E2EId == Properties && t.LocaleName == LocaleNames.Danish)
            .Select(t => t.Name).SingleAsync();

        Assert.That(await MovedNameAsync(), Is.EqualTo("Ejendomme (gammel)"));
        Assert.That(await BaseDbContext.MenuItemTranslations.AsNoTracking().Where(t => t.MenuItemId == group.Id)
            .Select(t => t.Name).ToListAsync(), Is.EqualTo(new[] { "Admin" }), "on: the group itself is not renamed");
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);
        Assert.That(await MovedNameAsync(), Is.EqualTo("Ejendomme"));
        Assert.That(await BaseDbContext.MenuItemTranslations.AsNoTracking().Where(t => t.MenuItemId == group.Id)
            .Select(t => t.Name).ToListAsync(), Is.EqualTo(new[] { "Admin" }), "the group itself is not renamed");
    }

    [Test]
    public async Task Startup_MarksAnOldEntryAnAdminRecreated()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        await SetNameAsync(Report, LocaleNames.Danish, "Compliance"); // as a recreated row: no suffix

        RunSeedDatabase();

        Assert.That((await NamesAsync(Report))[LocaleNames.Danish], Is.EqualTo("Compliance (gammel)"));
    }

    [Test]
    public async Task Off_WhenTheDeleteFails_TheSuffixStays()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        var failing = new FailingCommands(int.MaxValue, "DELETE", "FROM `MenuTemplates`");

        Assert.That((await CreateService(baseInterceptor: failing).SetAsync(false)).Success, Is.False);

        Assert.That(failing.Failed, Is.GreaterThan(0));
        Assert.That((await NamesAsync(Workers))[LocaleNames.Danish], Is.EqualTo("Medarbejdere (gammel)"),
            "the name change rolled back with the rest: the module is still on");
    }

    [Test]
    public async Task ModuleOff_StartupChangesNoName()
    {
        var before = await CoveredNamesAsync();

        RunSeedDatabase();

        // Names only: the startup sync gives Kemi and Halebid their icons, which is not this step's business.
        Assert.That(await CoveredNamesAsync(), Is.EqualTo(before));
    }
}
