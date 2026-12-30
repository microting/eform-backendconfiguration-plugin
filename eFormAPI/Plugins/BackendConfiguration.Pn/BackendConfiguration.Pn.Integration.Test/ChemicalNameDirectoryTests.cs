// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ChemicalNameDirectoryTests : TestBaseSetup
{
    private async Task<ChemicalNameDirectory> CreateSut()
    {
        var core = await GetCore();
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        return new ChemicalNameDirectory(BaseDbContext, coreHelper);
    }

    private async Task<EformUser> AddUserAsync(string first, string last)
    {
        var email = $"{Guid.NewGuid():N}@chemicals.test";
        var user = new EformUser
        {
            Email = email, UserName = email, FirstName = first, LastName = last, Locale = "da",
            EmailConfirmed = true, TimeZone = "Europe/Copenhagen", Formats = "de-DE",
        };
        BaseDbContext.Users.Add(user);
        await BaseDbContext.SaveChangesAsync();
        return user;
    }

    [Test]
    public async Task UserNames_ResolvesKnownUsers_SkipsUnknownAndZero()
    {
        var anna = await AddUserAsync("Anna", "Hansen");
        var sut = await CreateSut();

        var names = await sut.UserNamesAsync([anna.Id, 0, int.MaxValue]);

        Assert.That(names, Is.EquivalentTo(new Dictionary<int, string> { [anna.Id] = "Anna Hansen" }));
    }

    [Test]
    public async Task WorkerNames_ResolvesSdkSiteNames()
    {
        var site = new Site { Name = $"Worker {Guid.NewGuid():N}" };
        await site.Create(MicrotingDbContext!);
        var sut = await CreateSut();

        var names = await sut.WorkerNamesAsync([site.Id]);

        Assert.That(names[site.Id], Is.EqualTo(site.Name));
    }
}
