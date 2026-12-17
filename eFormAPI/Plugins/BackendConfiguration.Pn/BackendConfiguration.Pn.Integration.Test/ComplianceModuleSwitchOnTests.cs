namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Consts;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.NavigationMenu;

/// <summary>
/// Turning the compliance module on and off. On creates the admin-only menu entry (item and security group in one
/// transaction, so no restart is needed), then the flag, then the activation steps. Off deletes the entry's item and
/// template, then writes the flag, so neither the startup sync nor the host's template pass brings it back.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnTests : ComplianceModuleTestBase
{
    private sealed class RecordingStep(int order, List<string> log, bool fail = false, Func<Task<bool>>? flagProbe = null)
        : IComplianceModuleActivationStep
    {
        public int Order => order;

        public async Task RunAsync(CancellationToken ct)
        {
            log.Add($"step {order}" + (flagProbe == null ? "" : $" flag={await flagProbe()}"));
            if (fail)
            {
                throw new InvalidOperationException($"step {order} failed");
            }
        }
    }

    [Test]
    public async Task On_CreatesItemWithAdminGroup_InOneTransaction_BeforeRestart()
    {
        var lastRootPosition = await BaseDbContext.MenuItems.Where(x => x.ParentId == null).MaxAsync(x => x.Position);

        var result = await CreateService().SetAsync(true);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await IsOnAsync(), Is.True);
        var item = (await EntryItemsAsync()).Single();
        Assert.Multiple(() =>
        {
            Assert.That(item.MenuItemSecurityGroups.Select(x => x.SecurityGroup.Name), Is.EqualTo(new[] { AdminGroupName }));
            Assert.That(item.Type, Is.EqualTo(MenuItemTypeEnum.Link));
            Assert.That(item.ParentId, Is.Null);
            Assert.That(item.Position, Is.GreaterThan(lastRootPosition), "last in the root menu");
            Assert.That(item.Link, Is.EqualTo("/plugins/backend-configuration-pn/compliance-module/templates"));
            Assert.That(item.MenuTemplateId, Is.Not.Null);
            Assert.That(item.Translations.Single(t => t.LocaleName == LocaleNames.Danish).Name, Is.EqualTo("Compliance (ny)"));
            Assert.That(item.Translations, Has.Count.EqualTo(4));
        });
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(1));
        Assert.That((await CreateService().GetStatusAsync()).Model.Enabled, Is.True);
    }

    [Test]
    public async Task On_WithoutAdminGroup_Fails_AndStaysOff()
    {
        await RenameAdminGroupAsync();

        var result = await CreateService().SetAsync(true);

        Assert.That(result.Success, Is.False);
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(0), "no flag row");
        Assert.That(await EntryItemsAsync(), Is.Empty, "no menu item");
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0), "the transaction rolled the template back too");
    }

    [Test]
    public async Task Off_DeletesItemAndTemplate_AndStartupSyncAddsNeither()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");

        var result = await CreateService().SetAsync(false);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await IsOnAsync(), Is.False);
        Assert.That(await EntryItemsAsync(), Is.Empty);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0));

        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().GetNavigationMenu(null!));
        RunSeedDatabase();

        Assert.That(await EntryItemsAsync(), Is.Empty);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0));
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(1), "the row stays, with false");
    }

    [Test]
    public async Task OnAgain_WithLeftoverTemplate_ReusesIt_AndCreatesItemWithGroup()
    {
        // A template without an item: the host's template pass ran while the module was on, or an off failed halfway.
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        var leftover = await BaseDbContext.MenuTemplates.AsNoTracking().SingleAsync(x => x.E2EId == E2EId);

        var result = await CreateService().SetAsync(true);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1), "reused, not a second one");
        var item = (await EntryItemsAsync()).Single();
        Assert.That(item.MenuTemplateId, Is.EqualTo(leftover.Id));
        Assert.That(item.MenuItemSecurityGroups.Select(x => x.SecurityGroup.Name), Is.EqualTo(new[] { AdminGroupName }));
    }

    [Test]
    public async Task OnOffOn_OneFlagRowOneMenuItem()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True);
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "on twice changes nothing");

        Assert.That(await FlagRowCountAsync(), Is.EqualTo(1));
        Assert.That(await EntryItemsAsync(), Has.Count.EqualTo(1));
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
        Assert.That(await IsOnAsync(), Is.True);
    }

    [Test]
    public async Task Off_WhenMenuDeleteFails_FlagStaysOn_AndCallErrors()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var failing = new FailingCommands(int.MaxValue, "DELETE", "FROM `MenuItems`");

        var result = await CreateService(baseInterceptor: failing).SetAsync(false);

        Assert.That(failing.Failed, Is.GreaterThan(0), "the interceptor matched the item delete");
        Assert.That(result.Success, Is.False);
        Assert.That(await IsOnAsync(), Is.True, "the flag stays on");
        var item = (await EntryItemsAsync()).Single();
        Assert.That(item.MenuItemSecurityGroups, Has.Count.EqualTo(1), "the group delete was rolled back");
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Off_WhenFlagWriteFailsAfterDelete_RepeatedOffCompletesIt()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var failing = new FailingCommands(1, "UPDATE `PluginConfigurationValues`");
        var service = CreateService(pluginInterceptor: failing);

        var first = await service.SetAsync(false);

        Assert.That(first.Success, Is.False);
        Assert.That(failing.Failed, Is.EqualTo(1));
        Assert.That(await EntryItemsAsync(), Is.Empty, "the entry was deleted before the flag write");
        Assert.That(await IsOnAsync(), Is.True, "the flag write failed");

        var second = await service.SetAsync(false);

        Assert.That(second.Success, Is.True, second.Message);
        Assert.That(await IsOnAsync(), Is.False);
        Assert.That(await EntryItemsAsync(), Is.Empty);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0));
    }

    /// <summary>
    /// The off removed the entry but the flag write failed, so the flag is on and the tenant has no item and no
    /// template. The next startup must not let the menu sync add the row without a group (visible to every user).
    /// </summary>
    [Test]
    public async Task Off_FlagWriteFails_ThenSeedDatabase_EntryHasOnlyTheAdminGroup()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var failing = new FailingCommands(1, "UPDATE `PluginConfigurationValues`");
        Assert.That((await CreateService(pluginInterceptor: failing).SetAsync(false)).Success, Is.False, "arrange");
        Assert.That(failing.Failed, Is.EqualTo(1));
        Assert.That(await IsOnAsync(), Is.True, "arrange: the flag stayed on");
        Assert.That(await EntryItemsAsync(), Is.Empty, "arrange: the entry is gone");
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0), "arrange: and so is its template");

        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        RunSeedDatabase();

        var item = (await EntryItemsAsync()).Single();
        Assert.That(item.MenuItemSecurityGroups.Select(x => x.SecurityGroupId),
            Is.EqualTo(new[] { Microting.EformAngularFrontendBase.Infrastructure.Const.AuthConsts.DbIds.SecurityGroups.EformAdmins }),
            "group 1, and only group 1");
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task On_ThenSeedDatabase_KeepsOneItemWithTheAdminGroup()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");

        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        RunSeedDatabase();

        var item = (await EntryItemsAsync()).Single();
        Assert.That(item.MenuItemSecurityGroups.Select(x => x.SecurityGroup.Name), Is.EqualTo(new[] { AdminGroupName }));
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
    }

    /// <summary>An admin who deleted the entry in the menu editor (the template stays) keeps it deleted, as with every entry.</summary>
    [Test]
    public async Task On_AdminDeletedTheItem_SeedDatabaseDoesNotBringItBack()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var itemId = (await EntryItemsAsync()).Single().Id;
        await BaseDbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == itemId).ExecuteDeleteAsync();
        await BaseDbContext.MenuItemTranslations.Where(x => x.MenuItemId == itemId).ExecuteDeleteAsync();
        await BaseDbContext.MenuItems.Where(x => x.Id == itemId).ExecuteDeleteAsync();

        RunSeedDatabase();

        Assert.That(await EntryItemsAsync(), Is.Empty);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Off_OnMissingRow_InsertsNothing()
    {
        var result = await CreateService().SetAsync(false);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(0));
        Assert.That(await EntryItemsAsync(), Is.Empty);
    }

    [Test]
    public async Task On_RunsActivationStepsInOrder_AfterFlag()
    {
        var log = new List<string>();
        var steps = new IComplianceModuleActivationStep[]
        {
            new RecordingStep(20, log, flagProbe: IsOnAsync),
            new RecordingStep(10, log, flagProbe: IsOnAsync)
        };

        var result = await CreateService(steps).SetAsync(true);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(log, Is.EqualTo(new[] { "step 10 flag=True", "step 20 flag=True" }));
    }

    [Test]
    public async Task On_StepThrows_FlagStaysOn_AndCallReportsError()
    {
        var log = new List<string>();
        var steps = new IComplianceModuleActivationStep[]
        {
            new RecordingStep(10, log, fail: true),
            new RecordingStep(20, log)
        };

        var result = await CreateService(steps).SetAsync(true);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain(nameof(RecordingStep)));
        Assert.That(await IsOnAsync(), Is.True, "the flag stays on");
        Assert.That(await EntryItemsAsync(), Has.Count.EqualTo(1), "and so does the menu entry");
        Assert.That(log, Is.EqualTo(new[] { "step 10" }), "the later steps wait for the next switch-on");
    }

    [Test]
    public async Task On_RevivesARemovedRow_WithoutASecondRow()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Where(x => x.Name == ComplianceModuleSwitch.SettingName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState,
                Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed));
        Assert.That(await IsOnAsync(), Is.False, "arrange: a removed row is off");

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);

        Assert.That(await IsOnAsync(), Is.True);
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(1));
    }
}
