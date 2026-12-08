#nullable enable
using BackendConfiguration.Pn.Services.Leder;
using eFormCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities.Permissions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Leder fixtures. Fictional people only. Ids are always read back from what a create returns or looked up by name,
/// never assumed (Galera auto-increment offsets).
/// </summary>
public static class LederTestData
{
    /// <summary>A new group with this exact name (SecurityGroup.Name is not unique, so it always creates one).</summary>
    public static async Task<int> NewGroupAsync(BaseDbContext baseDb, string name)
    {
        var group = new SecurityGroup { Name = name, RedirectLink = "" };
        baseDb.SecurityGroups.Add(group);
        await baseDb.SaveChangesAsync();
        return group.Id;
    }

    /// <summary>The lowest-id group with this name, created when there is none.</summary>
    public static async Task<int> GroupByNameAsync(BaseDbContext baseDb, string name) =>
        await baseDb.SecurityGroups.Where(g => g.Name == name).OrderBy(g => g.Id).Select(g => (int?)g.Id)
            .FirstOrDefaultAsync() ?? await NewGroupAsync(baseDb, name);

    /// <summary>Adds the membership; <paramref name="removed"/> stores it soft-deleted (WorkflowState removed).</summary>
    public static async Task AddMemberAsync(BaseDbContext baseDb, int eformUserId, int groupId, bool removed = false)
    {
        var membership = new SecurityGroupUser { EformUserId = eformUserId, SecurityGroupId = groupId };
        if (removed)
        {
            membership.WorkflowState = Constants.WorkflowStates.Removed;
        }

        baseDb.SecurityGroupUsers.Add(membership);
        await baseDb.SaveChangesAsync();
    }

    /// <summary>Group names, sorted ordinally in memory (not by the DB collation): "Kun arkiv", "eForm users".</summary>
    public static async Task<List<string>> GroupNamesOfAsync(BaseDbContext baseDb, int eformUserId) =>
        (await baseDb.SecurityGroupUsers.AsNoTracking().Where(x => x.EformUserId == eformUserId)
            .Select(x => x.SecurityGroup.Name).ToListAsync()).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>A fresh non-admin login (role "user" not added), optionally in the named groups (created when missing).</summary>
    public static async Task<EformUser> LoginAsync(BaseDbContext baseDb, UserManager<EformUser> userManager,
        params string[] groupNames)
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var account = new EformUser
        {
            Email = email, UserName = email, FirstName = "Jane", LastName = "Doe", Locale = "da",
            EmailConfirmed = true, IsActive = true, TimeZone = "Europe/Copenhagen", Formats = "de-DE"
        };
        var created = await userManager.CreateAsync(account);
        Assert.That(created.Succeeded, Is.True, string.Join(",", created.Errors.Select(e => e.Description)));
        foreach (var name in groupNames)
        {
            await AddMemberAsync(baseDb, account.Id, await GroupByNameAsync(baseDb, name));
        }

        return account;
    }

    /// <summary>
    /// A delegated principal as the eForm host signs it in: "eForm users", a synthetic e-mail in delegated.invalid and,
    /// when <paramref name="provider"/> is set, a UserLogins row with that provider. No row models a login that only
    /// looks like a delegate.
    /// </summary>
    public static async Task<EformUser> DelegateAsync(BaseDbContext baseDb, UserManager<EformUser> userManager,
        string? provider, bool active = true)
    {
        var login = await LoginAsync(baseDb, userManager, "eForm users");
        var email = $"delegated-{Guid.NewGuid():N}@delegated.invalid";
        await baseDb.Users.Where(u => u.Id == login.Id).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.Email, email).SetProperty(u => u.UserName, email)
            .SetProperty(u => u.NormalizedEmail, email.ToUpperInvariant())
            .SetProperty(u => u.NormalizedUserName, email.ToUpperInvariant())
            .SetProperty(u => u.IsActive, active));
        if (provider != null)
        {
            baseDb.UserLogins.Add(new IdentityUserLogin<int>
                { LoginProvider = provider, ProviderKey = Guid.NewGuid().ToString("N"), UserId = login.Id });
            await baseDb.SaveChangesAsync();
        }

        return login;
    }

    /// <summary>A caller: id, JWT admin flag, and the first-user id (0 = none known).</summary>
    public static IUserService Caller(int userId, bool isAdmin = false, int firstUserId = 0)
    {
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(userId);
        userService.IsAdmin().Returns(isAdmin);
        userService.GetFirstUserIdInDb().Returns(Task.FromResult(firstUserId));
        return userService;
    }

    /// <summary>An ILederService stub with a fixed answer, for services that only consume the check.</summary>
    public static ILederService Leder(bool isLederOrAdmin)
    {
        var leder = Substitute.For<ILederService>();
        leder.IsLederOrAdminAsync(Arg.Any<LederLiveness?>()).Returns(Task.FromResult(isLederOrAdmin));
        return leder;
    }

    /// <summary>An IEFormCoreService whose GetCore() returns <paramref name="core"/>; with a null core it is a bare substitute.</summary>
    public static IEFormCoreService CoreHelper(Core? core = null)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        if (core != null)
        {
            coreHelper.GetCore().Returns(Task.FromResult(core));
        }

        return coreHelper;
    }

    /// <summary>A live SDK site: <see cref="Uid"/> = Sites.MicrotingUid (what SiteRead takes), <see cref="Id"/> = Sites.Id (the Leder key).</summary>
    public sealed record LiveSite(int Uid, int Id);

    /// <summary>
    /// A live SDK worker with <paramref name="email"/> on a new site, made the way CreateDeviceUser makes one
    /// (core.SiteCreate, then the worker's e-mail). Both site ids are read back, never assumed.
    /// </summary>
    public static async Task<LiveSite> LiveWorkerAsync(Core core, string email)
    {
        var lastName = $"Doe {Guid.NewGuid():N}";
        var siteDto = await core.SiteCreate($"Jane {lastName}", "Jane", lastName, email, "da");
        await using var sdk = core.DbContextHelper.GetDbContext();
        var worker = await sdk.Workers.SingleAsync(x => x.MicrotingUid == siteDto.WorkerUid);
        worker.Email = email;
        await worker.Update(sdk);
        var siteId = await sdk.Sites.AsNoTracking().Where(s => s.MicrotingUid == siteDto.SiteId).Select(s => s.Id)
            .SingleAsync();
        return new LiveSite(siteDto.SiteId, siteId);
    }
}
