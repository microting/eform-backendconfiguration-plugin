namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The "Logbøger" switch of the plugin settings page (<see cref="LogbooksSwitch"/>), written through the module's
/// switch service. On inserts the row at most once and then updates it; off only updates, so a tenant that never
/// ticked it keeps having no row; nothing ever deletes it. Turning the module off leaves the row alone: the switch
/// counts only while the module is on, so turning the module on again brings the earlier state back.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceLogbooksSwitchTests : ComplianceModuleTestBase
{
    [SetUp]
    public async Task NoLogbookRow()
    {
        await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Where(x => x.Name == LogbooksSwitch.SettingName).ExecuteDeleteAsync();
    }

    private async Task<List<PluginConfigurationValue>> LogbookRowsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == LogbooksSwitch.SettingName).ToListAsync();
    }

    private async Task<bool> StatusLogbooksAsync() => (await CreateService().GetStatusAsync()).Model.LogbooksEnabled;

    private async Task SetLogbooksAsync(bool enabled)
    {
        var result = await CreateService().SetLogbooksAsync(enabled);
        Assert.That(result.Success, Is.True, result.Message);
    }

    private async Task SetModuleAsync(bool enabled)
    {
        var result = await CreateService().SetAsync(enabled);
        Assert.That(result.Success, Is.True, result.Message);
    }

    [Test]
    public async Task Default_IsOff_AndModuleOnAloneWritesNoLogbookRow()
    {
        await SetModuleAsync(true);

        Assert.That(await LogbookRowsAsync(), Is.Empty);
        Assert.That(await StatusLogbooksAsync(), Is.False);
    }

    [Test]
    public async Task Off_OnMissingRow_WritesNoRow()
    {
        await SetModuleAsync(true);

        await SetLogbooksAsync(false);

        Assert.That(await LogbookRowsAsync(), Is.Empty);
        Assert.That(await StatusLogbooksAsync(), Is.False);
    }

    [Test]
    public async Task On_InsertsOneRowOnce_OffUpdatesIt_AndTheStatusFollows()
    {
        await SetModuleAsync(true);

        await SetLogbooksAsync(true);
        await SetLogbooksAsync(true);
        Assert.That((await LogbookRowsAsync()).Select(x => x.Value), Is.EqualTo(new[] { "true" }));
        Assert.That(await StatusLogbooksAsync(), Is.True);

        await SetLogbooksAsync(false);
        Assert.That((await LogbookRowsAsync()).Select(x => x.Value), Is.EqualTo(new[] { "false" }), "updated, never deleted");
        Assert.That(await StatusLogbooksAsync(), Is.False);
    }

    [Test]
    public async Task ModuleOff_KeepsTheRow_AndModuleOnAgainRestoresIt()
    {
        await SetModuleAsync(true);
        await SetLogbooksAsync(true);

        await SetModuleAsync(false);
        Assert.That((await LogbookRowsAsync()).Select(x => x.Value), Is.EqualTo(new[] { "true" }), "module off leaves the row");
        Assert.That(await StatusLogbooksAsync(), Is.False, "the switch counts only while the module is on");

        await SetModuleAsync(true);
        Assert.That(await StatusLogbooksAsync(), Is.True, "the earlier state is back");
        Assert.That(await LogbookRowsAsync(), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task On_RevivesARemovedRow_WithoutASecondRow()
    {
        await SetModuleAsync(true);
        await SetLogbooksAsync(true);
        await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Where(x => x.Name == LogbooksSwitch.SettingName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        Assert.That(await StatusLogbooksAsync(), Is.False, "arrange: a removed row is off");

        await SetLogbooksAsync(true);

        var row = (await LogbookRowsAsync()).Single();
        Assert.That(row.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
        Assert.That(await StatusLogbooksAsync(), Is.True);
    }
}
