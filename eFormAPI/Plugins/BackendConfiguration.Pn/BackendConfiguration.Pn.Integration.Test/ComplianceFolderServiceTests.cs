#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The compliance template folders over the real plugin database: the tree with its template counts, and the
/// refusals for locked and non-empty folders. The folder service reads no SDK row, so the templates here point at
/// made-up form ids.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceFolderServiceTests : TestBaseSetup
{
    [SetUp]
    public Task CleanComplianceTables() => ComplianceTemplateTestKit.CleanAsync(BackendConfigurationPnDbContext!);

    private ComplianceFolderService Sut() => new(BackendConfigurationPnDbContext!);

    private async Task<ControlFolder> FolderAsync(string name, int? parentId = null, bool locked = false,
        bool removed = false)
    {
        var folder = new ControlFolder { Name = name, ParentId = parentId, SortOrder = 1024, IsLocked = locked };
        await folder.Create(BackendConfigurationPnDbContext!);
        if (removed)
        {
            await folder.Delete(BackendConfigurationPnDbContext!);
        }

        return folder;
    }

    private async Task TemplateAsync(int? folderId, int checkListId = 9000, bool removed = false)
    {
        var template = new ControlTemplate
        {
            CheckListId = checkListId, ControlFolderId = folderId, Type = ControlTemplateType.ScheduledControl
        };
        await template.Create(BackendConfigurationPnDbContext!);
        if (removed)
        {
            await template.Delete(BackendConfigurationPnDbContext!);
        }
    }

    private async Task<ControlFolder> ReadAsync(int id)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlFolders.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private static Task<int> StatusOfAsync(Func<Task> call) => ComplianceTemplateTestKit.StatusOfAsync(call);

    [Test]
    public async Task Tree_CountsLiveTemplatesPerFolder_IncludingSubfolders()
    {
        var miljo = await FolderAsync("Miljøtilsyn");
        var kontrolplan = await FolderAsync("Kontrolplan", miljo.Id);
        var stalde = await FolderAsync("Stalde", kontrolplan.Id);
        var egne = await FolderAsync("Egne");
        await FolderAsync("Slettet", removed: true);

        await TemplateAsync(miljo.Id);
        await TemplateAsync(kontrolplan.Id);
        await TemplateAsync(kontrolplan.Id);
        await TemplateAsync(kontrolplan.Id, removed: true);
        await TemplateAsync(kontrolplan.Id, checkListId: 0);
        await TemplateAsync(stalde.Id);
        await TemplateAsync(null);

        var tree = (await Sut().GetTreeAsync()).Model;

        Assert.That(tree.Select(x => x.Name), Is.EqualTo(new[] { "Egne", "Miljøtilsyn" }), "removed folder left out");
        var miljoNode = tree.Single(x => x.Id == miljo.Id);
        var kontrolplanNode = miljoNode.Children.Single();
        Assert.Multiple(() =>
        {
            Assert.That(miljoNode.TemplateCount, Is.EqualTo(4), "own 1 + Kontrolplan 2 + Stalde 1");
            Assert.That(kontrolplanNode.Id, Is.EqualTo(kontrolplan.Id));
            Assert.That(kontrolplanNode.ParentId, Is.EqualTo(miljo.Id));
            Assert.That(kontrolplanNode.TemplateCount, Is.EqualTo(3), "removed and CheckListId 0 are not counted");
            Assert.That(kontrolplanNode.Children.Single().TemplateCount, Is.EqualTo(1));
            Assert.That(tree.Single(x => x.Id == egne.Id).TemplateCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Create_PlacesTheFolderLast_AndRefusesAnInvalidName()
    {
        var parent = await FolderAsync("Egne");
        var first = (await Sut().CreateAsync(new ComplianceFolderCreateModel { Name = " Stald 1 ", ParentId = parent.Id })).Model;
        var second = (await Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "Stald 2", ParentId = parent.Id })).Model;

        Assert.That((await ReadAsync(first)).Name, Is.EqualTo("Stald 1"));
        Assert.That((await ReadAsync(second)).SortOrder, Is.GreaterThan((await ReadAsync(first)).SortOrder));
        Assert.That(await StatusOfAsync(() => Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "  " })),
            Is.EqualTo(StatusCodes.Status400BadRequest));
        Assert.That(await StatusOfAsync(() =>
                Sut().CreateAsync(new ComplianceFolderCreateModel { Name = new string('æ', 251) })),
            Is.EqualTo(StatusCodes.Status400BadRequest));
        Assert.That(await StatusOfAsync(() =>
                Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "Under ingen", ParentId = 987654 })),
            Is.EqualTo(StatusCodes.Status404NotFound));
    }

    [Test]
    public async Task LockedFolder_RenameMoveDelete_Answer409()
    {
        var locked = await FolderAsync("Miljøtilsyn", locked: true);
        var other = await FolderAsync("Egne");

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(locked.Id,
            new ComplianceFolderUpdateModel { Name = "Omdøbt", SortOrder = locked.SortOrder })), Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(locked.Id,
            new ComplianceFolderUpdateModel { Name = locked.Name, ParentId = other.Id, SortOrder = locked.SortOrder })),
            Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => Sut().DeleteAsync(locked.Id)), Is.EqualTo(409));

        var stored = await ReadAsync(locked.Id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Name, Is.EqualTo("Miljøtilsyn"));
            Assert.That(stored.ParentId, Is.Null);
            Assert.That(stored.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(stored.Version, Is.EqualTo(1), "nothing written");
        });
    }

    [Test]
    public async Task Create_UnderLockedFolder_Answers409_NothingWritten()
    {
        var locked = await FolderAsync("Miljøtilsyn", locked: true);
        var before = await BackendConfigurationPnDbContext!.ControlFolders.CountAsync();

        Assert.That(await StatusOfAsync(() =>
                Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "Egen", ParentId = locked.Id })),
            Is.EqualTo(409));

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlFolders.CountAsync(), Is.EqualTo(before));
        Assert.That(await db.ControlFolderVersions.CountAsync(x => x.Name == "Egen"), Is.EqualTo(0));
    }

    [Test]
    public async Task Move_IntoLockedFolder_Answers409_NothingWritten()
    {
        var locked = await FolderAsync("Miljøtilsyn", locked: true);
        var own = await FolderAsync("Egne");

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(own.Id,
            new ComplianceFolderUpdateModel { Name = "Egne", ParentId = locked.Id, SortOrder = own.SortOrder })),
            Is.EqualTo(409));

        var stored = await ReadAsync(own.Id);
        Assert.That((stored.ParentId, stored.Version), Is.EqualTo(((int?)null, 1)), "nothing written");

        // A folder that already lies there (e.g. from before this check) can still be renamed in place: the check
        // applies only when the parent changes.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlFolders.Where(x => x.Id == own.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(f => f.ParentId, (int?)locked.Id));
        }

        BackendConfigurationPnDbContext!.ChangeTracker.Clear(); // the service's context tracks the folder as created

        await Sut().UpdateAsync(own.Id,
            new ComplianceFolderUpdateModel { Name = "Egne 2", ParentId = locked.Id, SortOrder = own.SortOrder });
        Assert.That((await ReadAsync(own.Id)).Name, Is.EqualTo("Egne 2"));
    }

    [Test]
    public async Task Update_RenamesAndMoves_ButNotUnderItself()
    {
        var top = await FolderAsync("Egne");
        var child = await FolderAsync("Stalde", top.Id);
        var other = await FolderAsync("Andet");

        await Sut().UpdateAsync(child.Id, new ComplianceFolderUpdateModel { Name = "Stalde 2", ParentId = other.Id, SortOrder = 5 });
        var moved = await ReadAsync(child.Id);
        Assert.That((moved.Name, moved.ParentId, moved.SortOrder), Is.EqualTo(("Stalde 2", (int?)other.Id, 5)));

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(other.Id,
            new ComplianceFolderUpdateModel { Name = "Andet", ParentId = child.Id })), Is.EqualTo(400));
        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(other.Id,
            new ComplianceFolderUpdateModel { Name = "Andet", ParentId = other.Id })), Is.EqualTo(400));
    }

    [Test]
    public async Task DeleteFolder_WithTemplateOrChild_Answers409_EmptyIsSoftDeleted()
    {
        var withTemplate = await FolderAsync("Med skabelon");
        await TemplateAsync(withTemplate.Id);
        var withChild = await FolderAsync("Med undermappe");
        await FolderAsync("Undermappe", withChild.Id);
        var withRemovedOnly = await FolderAsync("Kun slettede");
        await TemplateAsync(withRemovedOnly.Id, removed: true);
        await FolderAsync("Slettet undermappe", withRemovedOnly.Id, removed: true);

        Assert.That(await StatusOfAsync(() => Sut().DeleteAsync(withTemplate.Id)), Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => Sut().DeleteAsync(withChild.Id)), Is.EqualTo(409));
        Assert.That((await Sut().DeleteAsync(withRemovedOnly.Id)).Success, Is.True);

        Assert.That((await ReadAsync(withTemplate.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
        Assert.That((await ReadAsync(withChild.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
        Assert.That((await ReadAsync(withRemovedOnly.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed),
            "soft deleted: the row stays");
        Assert.That(await StatusOfAsync(() => Sut().DeleteAsync(withRemovedOnly.Id)), Is.EqualTo(404));
    }

    // ------------------------------------------------------------------ S2: three levels, delete an empty tree

    [Test]
    public async Task Create_AFourthLevel_Answers400_NothingWritten()
    {
        var top = await FolderAsync("Egne");
        var middle = await FolderAsync("Stalde", top.Id);
        var third = (await Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "Stald 1", ParentId = middle.Id })).Model;
        var before = await BackendConfigurationPnDbContext!.ControlFolders.CountAsync();

        Assert.That(await StatusOfAsync(() =>
                Sut().CreateAsync(new ComplianceFolderCreateModel { Name = "Sti 1", ParentId = third })),
            Is.EqualTo(400));

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlFolders.CountAsync(), Is.EqualTo(before), "nothing written");
    }

    [Test]
    public async Task Move_ThatMakesAFourthLevel_Answers400_WithinThreeLevelsIsMoved()
    {
        var top = await FolderAsync("Egne");
        var middle = await FolderAsync("Stalde", top.Id);
        var branch = await FolderAsync("Gylle");
        await FolderAsync("Beholder 1", branch.Id);
        var leaf = await FolderAsync("Løs");

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(branch.Id,
                new ComplianceFolderUpdateModel { Name = branch.Name, ParentId = middle.Id, SortOrder = 1 })),
            Is.EqualTo(400), "Gylle › Beholder 1 under Egne › Stalde would be four levels");
        Assert.That((await ReadAsync(branch.Id)).ParentId, Is.Null, "nothing written");

        await Sut().UpdateAsync(branch.Id, new ComplianceFolderUpdateModel { Name = branch.Name, ParentId = top.Id, SortOrder = 1 });
        await Sut().UpdateAsync(leaf.Id, new ComplianceFolderUpdateModel { Name = leaf.Name, ParentId = middle.Id, SortOrder = 1 });
        Assert.That(((await ReadAsync(branch.Id)).ParentId, (await ReadAsync(leaf.Id)).ParentId),
            Is.EqualTo(((int?)top.Id, (int?)middle.Id)), "three levels are allowed");
    }

    [Test]
    public async Task DeleteTree_RemovesAnEmptyFolderAndEverythingBelowIt()
    {
        var top = await FolderAsync("Egne");
        var middle = await FolderAsync("Stalde", top.Id);
        var third = await FolderAsync("Stald 1", middle.Id);
        var sibling = await FolderAsync("Gylle", top.Id);
        var other = await FolderAsync("Andet");
        await TemplateAsync(middle.Id, removed: true);
        await TemplateAsync(third.Id, checkListId: 0);

        Assert.That((await Sut().DeleteTreeAsync(top.Id)).Success, Is.True);

        foreach (var id in new[] { top.Id, middle.Id, third.Id, sibling.Id })
        {
            Assert.That((await ReadAsync(id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed), $"folder {id}");
        }

        Assert.That((await ReadAsync(other.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
        Assert.That(await StatusOfAsync(() => Sut().DeleteTreeAsync(top.Id)), Is.EqualTo(404));
    }

    [Test]
    public async Task DeleteTree_WithATemplateOrALockedFolderInIt_Answers409_NothingRemoved()
    {
        var withTemplate = await FolderAsync("Med skabelon");
        var deep = await FolderAsync("Under", withTemplate.Id);
        await TemplateAsync((await FolderAsync("Nederst", deep.Id)).Id);
        var withLocked = await FolderAsync("Med låst");
        var locked = await FolderAsync("Miljøtilsyn", withLocked.Id, locked: true);

        Assert.That(await StatusOfAsync(() => Sut().DeleteTreeAsync(withTemplate.Id)), Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => Sut().DeleteTreeAsync(withLocked.Id)), Is.EqualTo(409));
        Assert.That(await StatusOfAsync(() => Sut().DeleteTreeAsync(locked.Id)), Is.EqualTo(409));

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlFolders.CountAsync(x => x.WorkflowState == Constants.WorkflowStates.Removed),
            Is.EqualTo(0), "nothing removed");
    }
}
