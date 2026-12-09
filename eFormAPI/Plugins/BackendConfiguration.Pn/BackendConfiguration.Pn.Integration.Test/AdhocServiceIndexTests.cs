/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Drives <see cref="BackendConfigurationAdhocService.IndexTasks"/> (M5/P2) -
/// the dashboard table query that replaces <c>AdhocController</c>'s former
/// in-memory <c>ApplyFiltersAndPaging</c>/<c>ApplySort</c> (B6's own report
/// flagged that approach as untested and a scale risk). Every filter here is
/// pushed into SQL against <see cref="BackendConfigurationPnDbContext"/>
/// directly, so these tests exercise the real translated queries against
/// MariaDB, not an in-memory provider.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceIndexTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    // See AdhocServiceReferenceDataTests' identical [SetUp] doc comment for
    // why this fixture-local cleanup exists.
    [SetUp]
    public async Task CleanAdhocTables()
    {
        BackendConfigurationPnDbContext!.AdhocTaskTags.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskTags);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskAssignments.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskAssignments);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskAssignmentLogs.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskAssignmentLogs);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskComments.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskComments);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskPhotos.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskPhotos);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTasks.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTasks);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTags.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTags);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocAreas.RemoveRange(
            BackendConfigurationPnDbContext.AdhocAreas);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private BackendConfigurationAdhocService CreateSut()
    {
        return AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
    }

    private async Task<Property> CreatePropertyAsync(string? name = null)
    {
        var property = new Property
        {
            Name = name ?? Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return property;
    }

    private async Task GrantPropertyAccessAsync(int propertyId, int workerId)
    {
        var propertyWorker = new PropertyWorker
        {
            PropertyId = propertyId,
            WorkerId = workerId,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await BackendConfigurationPnDbContext!.PropertyWorkers.AddAsync(propertyWorker);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private static AdhocTaskCreateModel MakeCreateModel(
        int propertyId,
        string? title = null,
        int? areaId = null,
        List<int>? tagIds = null,
        List<int>? assignedWorkerIds = null)
    {
        return new AdhocTaskCreateModel
        {
            Title = title ?? Guid.NewGuid().ToString(),
            Description = "desc",
            PropertyId = propertyId,
            AreaId = areaId,
            TagIds = tagIds ?? [],
            AssignedWorkerIds = assignedWorkerIds ?? [],
        };
    }

    [Test]
    public async Task IndexTasks_IsAdmin_ReturnsCountsAcrossAllStatuses()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var open = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));
        var toComplete = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));
        var toArchive = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));
        await sut.SetCompleted(AdhocTestKit.Owner(), toComplete.Id, true);
        await sut.SetCompleted(AdhocTestKit.Owner(), toArchive.Id, true);
        await sut.Archive(AdhocTestKit.Owner(), toArchive.Id);

        var result = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel());

        Assert.That(result.OpenCount, Is.EqualTo(1));
        Assert.That(result.CompletedCount, Is.EqualTo(1));
        Assert.That(result.ArchivedCount, Is.EqualTo(1));
        Assert.That(result.Total, Is.EqualTo(3));
        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { open.Id, toComplete.Id, toArchive.Id }));
    }

    [Test]
    public async Task IndexTasks_StatusFilter_NarrowsEntities_ButCountsStayAcrossAllStatuses()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var open = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));
        var completed = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));
        await sut.SetCompleted(AdhocTestKit.Owner(), completed.Id, true);

        var result = await sut.IndexTasks(AdhocTestKit.Owner(),new AdhocTaskFiltersModel
        {
            Status = AdhocTaskStatusFilter.Open,
        });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { open.Id }));
        Assert.That(result.Total, Is.EqualTo(1));
        // Counts unaffected by the Status filter itself.
        Assert.That(result.OpenCount, Is.EqualTo(1));
        Assert.That(result.CompletedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task IndexTasks_NonAdmin_OnlyReturnsCallersVisibleTasks()
    {
        // Exercises a parameter combination no current caller produces.
        // IndexTasks has NO gRPC call site at all - AdhocGrpcService never
        // calls it (its 19 call sites cover only ListProperties (twice),
        // ListTasks, GetTask, CreateTask, UpdateTask, SetCompleted, Archive,
        // Reopen, Delete, AddComment, ListAreas, ListWorkers, ListTags,
        // CreateTag, RenameTag, DeleteTag, SavePhoto and GetPhoto) - so the
        // web is its only caller, and since
        // 2026-08-24 the web always passes isAdmin: true. Unlike the
        // RequireCreator/tag-guard tests elsewhere, this does NOT keep the
        // gRPC path narrow; there is no gRPC path here to keep narrow.
        // It is kept because it pins the non-full-access branch of the
        // shared visibility predicate as a contract: if a caller ever passes
        // false again (a mobile index, a scoped report), this is what says
        // what that must mean. Deleting it would leave the branch untested.
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);
        await GrantPropertyAccessAsync(property.Id, 7);
        var sut = CreateSut();

        var mine = await sut.CreateTask(AdhocTestKit.Worker(1), MakeCreateModel(property.Id));
        var notMine = await sut.CreateTask(AdhocTestKit.Worker(7), MakeCreateModel(property.Id));

        var result = await sut.IndexTasks(AdhocTestKit.Worker(1), new AdhocTaskFiltersModel());

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { mine.Id }));
        Assert.That(result.Entities.Select(t => t.Id), Does.Not.Contain(notMine.Id));
    }

    [Test]
    public async Task IndexTasks_PropertyFilter_NarrowsToThatProperty()
    {
        var propertyA = await CreatePropertyAsync();
        var propertyB = await CreatePropertyAsync();
        var sut = CreateSut();

        var taskA = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(propertyA.Id));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(propertyB.Id));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { PropertyId = propertyA.Id });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { taskA.Id }));
    }

    [Test]
    public async Task IndexTasks_AreaFilter_NarrowsToThatArea()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Barn" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var inArea = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, areaId: area.Id));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { AreaId = area.Id });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { inArea.Id }));
    }

    [Test]
    public async Task IndexTasks_SearchText_MatchesTitleOrDescription()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var match = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: "Broken window"));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: "Leaking pipe"));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { SearchText = "window" });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { match.Id }));
    }

    [Test]
    public async Task IndexTasks_TagFilter_Any_MatchesTaskWithAtLeastOneTag()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();
        var tagA = await sut.CreateTag(AdhocTestKit.Worker(1), "a");
        var tagB = await sut.CreateTag(AdhocTestKit.Worker(1), "b");

        var hasA = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, tagIds: [tagA.Id]));
        var hasB = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, tagIds: [tagB.Id]));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(),new AdhocTaskFiltersModel
        {
            TagIds = [tagA.Id, tagB.Id],
            TagsMatchAll = false,
        });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { hasA.Id, hasB.Id }));
    }

    [Test]
    public async Task IndexTasks_TagFilter_All_RequiresEveryTag()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();
        var tagA = await sut.CreateTag(AdhocTestKit.Worker(1), "a");
        var tagB = await sut.CreateTag(AdhocTestKit.Worker(1), "b");

        var hasBoth = await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, tagIds: [tagA.Id, tagB.Id]));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, tagIds: [tagA.Id]));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(),new AdhocTaskFiltersModel
        {
            TagIds = [tagA.Id, tagB.Id],
            TagsMatchAll = true,
        });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { hasBoth.Id }));
    }

    [Test]
    public async Task IndexTasks_Paging_ReturnsRequestedPageAndTotal()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();
        for (var i = 0; i < 5; i++)
        {
            await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: $"Task {i}"));
        }

        var page1 = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { PageNumber = 1, PageSize = 2 });
        var page2 = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { PageNumber = 2, PageSize = 2 });

        Assert.That(page1.Total, Is.EqualTo(5));
        Assert.That(page1.Entities, Has.Count.EqualTo(2));
        Assert.That(page2.Entities, Has.Count.EqualTo(2));
        Assert.That(page1.Entities.Select(t => t.Id), Is.Not.EquivalentTo(page2.Entities.Select(t => t.Id)));
    }

    [Test]
    public async Task IndexTasks_Paging_ClampsPageSizeTo100()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        // Bulk-insert directly (single SaveChanges) - 105 CreateTask round
        // trips would dominate this fixture's runtime for no extra coverage.
        for (var i = 0; i < 105; i++)
        {
            BackendConfigurationPnDbContext!.AdhocTasks.Add(new AdhocTaskEntity
            {
                Title = $"Bulk {i}",
                Description = "d",
                PropertyId = property.Id,
                CreatedByWorkerId = 1,
                WorkflowState = Constants.WorkflowStates.Created,
            });
        }
        await BackendConfigurationPnDbContext!.SaveChangesAsync();

        // A caller-supplied page size above the cap must be clamped to 100
        // server-side, never honored verbatim.
        var result = await sut.IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { PageNumber = 1, PageSize = 1000 });

        Assert.That(result.Total, Is.EqualTo(105));
        Assert.That(result.Entities, Has.Count.EqualTo(100));
    }

    [Test]
    public async Task IndexTasks_SortByTitle_Ascending()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: "Bravo"));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: "Alpha"));
        await sut.CreateTask(AdhocTestKit.Owner(), MakeCreateModel(property.Id, title: "Charlie"));

        var result = await sut.IndexTasks(AdhocTestKit.Owner(),new AdhocTaskFiltersModel
        {
            SortColumn = "title",
            SortAscending = true,
        });

        Assert.That(result.Entities.Select(t => t.Title), Is.EqualTo(new[] { "Alpha", "Bravo", "Charlie" }));
    }
}
