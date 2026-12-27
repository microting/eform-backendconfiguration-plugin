namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.PluginMenuSyncService;
using Microsoft.EntityFrameworkCore;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Menu;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

/// <summary>
/// R17-menu A: the Compliance (ny) menu entry stays on exactly the "eForm admins" group. A group an admin added by
/// hand in the menu editor (here one a non-admin login is in) is removed at every startup sync and at every switch-on,
/// so that non-admin never sees the entry. The host's menu shows a row to the users of its groups.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleMenuAdminOnlyTests : ComplianceModuleTestBase
{
    /// <summary>The module on, then a hand-added group with a non-admin member on the entry: its group id.</summary>
    private async Task<int> HandAddedGroupWithANonAdminAsync()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange: module on");
        var groupId = await LederTestData.NewGroupAsync(BaseDbContext, $"Driftsledere {Guid.NewGuid():N}");
        // A plain web login without the admin role, as a menu group member (no UserManager: this fixture's tenant
        // reset owns the roles table).
        var email = $"{Guid.NewGuid():N}@example.com";
        var login = new EformUser
        {
            Email = email, UserName = email, NormalizedEmail = email.ToUpperInvariant(),
            NormalizedUserName = email.ToUpperInvariant(), FirstName = "Jane", LastName = "Doe", IsActive = true,
            EmailConfirmed = true, Locale = "da", TimeZone = "Europe/Copenhagen", Formats = "de-DE"
        };
        BaseDbContext.Users.Add(login);
        await BaseDbContext.SaveChangesAsync();
        Assert.That(await BaseDbContext.UserRoles.AnyAsync(x => x.UserId == login.Id), Is.False, "arrange: not an admin");
        await LederTestData.AddMemberAsync(BaseDbContext, login.Id, groupId);
        var itemId = (await EntryItemsAsync()).Single().Id;
        BaseDbContext.MenuItemSecurityGroups.Add(new MenuItemSecurityGroup { MenuItemId = itemId, SecurityGroupId = groupId });
        await BaseDbContext.SaveChangesAsync();
        BaseDbContext.ChangeTracker.Clear();
        Assert.That((await EntryItemsAsync()).Single().MenuItemSecurityGroups, Has.Count.EqualTo(2), "arrange");
        return groupId;
    }

    private async Task<List<string>> EntryGroupNamesAsync() =>
        (await EntryItemsAsync()).Single().MenuItemSecurityGroups.Select(x => x.SecurityGroup.Name).ToList();

    [Test]
    public async Task Startup_RemovesAHandAddedGroup_KeepsOnlyEformAdmins()
    {
        var groupId = await HandAddedGroupWithANonAdminAsync();

        RunSeedDatabase();

        Assert.That(await EntryGroupNamesAsync(), Is.EqualTo(new[] { AdminGroupName }));
        Assert.That(await BaseDbContext.SecurityGroups.AnyAsync(x => x.Id == groupId), Is.True,
            "the group itself is left alone, only its menu link is removed");
    }

    [Test]
    public async Task SwitchOnAgain_RemovesAHandAddedGroup()
    {
        await HandAddedGroupWithANonAdminAsync();

        Assert.That((await CreateService().SetAsync(true)).Success, Is.True);

        Assert.That(await EntryGroupNamesAsync(), Is.EqualTo(new[] { AdminGroupName }));
    }

    [Test]
    public async Task AnEntryThatLostTheAdminGroup_GetsItBack()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");
        var itemId = (await EntryItemsAsync()).Single().Id;
        await BaseDbContext.MenuItemSecurityGroups.Where(x => x.MenuItemId == itemId).ExecuteDeleteAsync();

        var changed = new PluginMenuSyncService(BaseDbContext)
            .KeepOnlyAdminGroup(E2EId);

        Assert.That(changed, Is.EqualTo(1));
        Assert.That(await EntryGroupNamesAsync(), Is.EqualTo(new[] { AdminGroupName }));
    }

    [Test]
    public async Task OnlyEformAdmins_AlreadyRight_ChangesNothing()
    {
        Assert.That((await CreateService().SetAsync(true)).Success, Is.True, "arrange");

        var changed = new PluginMenuSyncService(BaseDbContext)
            .KeepOnlyAdminGroup(E2EId);

        Assert.That(changed, Is.Zero);
        Assert.That(await EntryGroupNamesAsync(), Is.EqualTo(new[] { AdminGroupName }));
    }

    [Test]
    public async Task NoAdminGroup_StripsNothing()
    {
        await HandAddedGroupWithANonAdminAsync();
        await RenameAdminGroupAsync();

        var changed = new PluginMenuSyncService(BaseDbContext)
            .KeepOnlyAdminGroup(E2EId);

        Assert.That(changed, Is.Zero, "without the admin group the entry is not left with no group at all");
        Assert.That((await EntryItemsAsync()).Single().MenuItemSecurityGroups, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task ModuleOff_NoEntry_IsANoOp()
    {
        var changed = new PluginMenuSyncService(BaseDbContext)
            .KeepOnlyAdminGroup(E2EId);

        Assert.That(changed, Is.Zero);
        Assert.That(await EntryItemsAsync(), Is.Empty);
    }
}
