#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The folder hooks in the task service (spec §12, §17.1): the index folder filter (W7), the row's folder path, and
/// create with <c>folderId</c>.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceFolderIndexTests : TestBaseSetup
{
    private static int _nextSite = 84000;

    private static readonly AdhocActor Owner = AdhocTestKit.Owner();

    [SetUp]
    public async Task CleanAdhocTables()
    {
        await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync(
            "SET FOREIGN_KEY_CHECKS = 0; DELETE FROM AdhocTaskEvents; DELETE FROM AdhocTaskAssignmentLogs; " +
            "DELETE FROM AdhocTaskAssignments; DELETE FROM AdhocTaskTags; DELETE FROM AdhocTaskVersions; " +
            "DELETE FROM AdhocTasks; DELETE FROM AdhocFolderVersions; DELETE FROM AdhocFolders; SET FOREIGN_KEY_CHECKS = 1;");
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext, false);
    }

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private async Task<AdhocFolder> FolderAsync(string name, int? parentId = null)
    {
        var folder = new AdhocFolder { Name = name, ParentId = parentId, SortOrder = 1024 };
        await folder.Create(BackendConfigurationPnDbContext!);
        return folder;
    }

    private async Task<AdhocTaskEntity> TaskAsync(int propertyId, int? folderId, string title)
    {
        var task = new AdhocTaskEntity { Title = title, Description = "", PropertyId = propertyId, FolderId = folderId };
        await task.Create(BackendConfigurationPnDbContext!);
        return task;
    }

    /// <summary>Drift › Stalde › Stald 3 with one task in each, plus one task without a folder.</summary>
    private async Task<(AdhocFolder Top, AdhocFolder Mid, AdhocFolder Leaf)> SeedAsync()
    {
        var property = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var top = await FolderAsync("Drift");
        var mid = await FolderAsync("Stalde", top.Id);
        var leaf = await FolderAsync("Stald 3", mid.Id);
        await TaskAsync(property, top.Id, "top");
        await TaskAsync(property, mid.Id, "mid");
        await TaskAsync(property, leaf.Id, "leaf");
        await TaskAsync(property, null, "loose");
        return (top, mid, leaf);
    }

    private async Task<List<string>> TitlesAsync(AdhocTaskFiltersModel filters) =>
        (await Sut().IndexTasks(Owner, filters)).Entities.Select(t => t.Title).Order().ToList();

    [Test]
    public async Task IndexFilter_FolderIncludesSubfoldersByDefault()
    {
        var (_, mid, _) = await SeedAsync();

        Assert.That(await TitlesAsync(new AdhocTaskFiltersModel { FolderId = mid.Id }),
            Is.EqualTo(new[] { "leaf", "mid" }));
    }

    [Test]
    public async Task IndexFilter_WithoutSubfolders()
    {
        var (top, _, _) = await SeedAsync();

        Assert.That(await TitlesAsync(new AdhocTaskFiltersModel { FolderId = top.Id, IncludeSubfolders = false }),
            Is.EqualTo(new[] { "top" }));
    }

    [Test]
    public async Task IndexFilter_NoFolder()
    {
        var (top, _, _) = await SeedAsync();

        // noFolder wins over a folder id sent along with it.
        Assert.That(await TitlesAsync(new AdhocTaskFiltersModel { NoFolder = true, FolderId = top.Id }),
            Is.EqualTo(new[] { "loose" }));
    }

    [Test]
    public async Task IndexRows_CarryTheFolderPath()
    {
        var (_, _, leaf) = await SeedAsync();

        var rows = (await Sut().IndexTasks(Owner, new AdhocTaskFiltersModel())).Entities.ToDictionary(t => t.Title);

        Assert.That(rows["leaf"].FolderPath, Is.EqualTo("Drift › Stalde › Stald 3"));
        Assert.That(rows["top"].FolderPath, Is.EqualTo("Drift"));
        Assert.That(rows["loose"].FolderPath, Is.Null);
        Assert.That((await Sut().GetTask(Owner, rows["leaf"].Id)).FolderPath, Is.EqualTo("Drift › Stalde › Stald 3"));
        Assert.That(rows["leaf"].FolderId, Is.EqualTo(leaf.Id));
    }

    [Test]
    public async Task CreateTask_WithFolderId_ByLeader_LandsInTheFolder()
    {
        var property = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var folder = await FolderAsync("Drift");
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        var leaderSite = Interlocked.Increment(ref _nextSite);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property, leaderSite);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leaderSite);
        var employeeSite = Interlocked.Increment(ref _nextSite);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property, employeeSite);

        var byLeader = await Sut().CreateTask(AdhocTestKit.WebUser(leaderSite, false, leaderSite),
            new AdhocTaskCreateModel { Title = "Fix the leak", PropertyId = property, FolderId = folder.Id });
        var byEmployee = await Sut().CreateTask(AdhocTestKit.WebUser(employeeSite, false, employeeSite),
            new AdhocTaskCreateModel { Title = "Fix the gate", PropertyId = property, FolderId = folder.Id });

        Assert.That(byLeader.FolderId, Is.EqualTo(folder.Id));
        Assert.That(byEmployee.FolderId, Is.Null, "a non-leader's folder is ignored");
    }

    [Test]
    public async Task CreateTask_WithRemovedFolder_IsRefused()
    {
        var property = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var folder = await FolderAsync("Gammel");
        await folder.Delete(BackendConfigurationPnDbContext!);

        await Assert.ThrowsAsync<ArgumentException>(() => Sut().CreateTask(Owner,
            new AdhocTaskCreateModel { Title = "Fix the leak", PropertyId = property, FolderId = folder.Id }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }
}
