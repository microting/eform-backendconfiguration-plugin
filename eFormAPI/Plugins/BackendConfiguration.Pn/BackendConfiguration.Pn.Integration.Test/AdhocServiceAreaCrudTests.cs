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
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Drives the area mutation trio (CreateAreas/RenameArea/DeleteArea, spec
/// 2026-07-30-adhoc-area-management-design.md). Same fixture conventions as
/// <see cref="AdhocServiceReferenceDataTests"/>: FK-safe [SetUp] cleanup
/// because the Adhoc* tables postdate the raw SQL bootstrap script.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceAreaCrudTests : TestBaseSetup
{
    [SetUp]
    public async Task CleanAdhocTables()
    {
        BackendConfigurationPnDbContext!.AdhocTasks.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTasks);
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

    // --- CreateAreas ---

    [Test]
    public async Task CreateAreas_CreatesTrimmedAreas_AndReturnsRefreshedList()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var result = await sut.CreateAreas(AdhocTestKit.Owner(), property.Id, ["  Lade  ", "Stald"]);

        Assert.That(result.Select(a => a.Name), Is.EquivalentTo(new[] { "Lade", "Stald" }));
        var stored = await BackendConfigurationPnDbContext!.AdhocAreas.ToListAsync();
        Assert.That(stored.Select(a => a.Name), Is.EquivalentTo(new[] { "Lade", "Stald" }));
        Assert.That(stored.All(a => a.PropertyId == property.Id), Is.True);
    }

    [Test]
    public async Task CreateAreas_SkipsEmpties_InBatchDuplicates_AndExistingActives_CaseInsensitively()
    {
        var property = await CreatePropertyAsync();
        var existing = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await existing.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.CreateAreas(
            AdhocTestKit.Owner(),
            property.Id,
            ["", "  ", "lade", "Stald", "STALD", "Mark"]);

        Assert.That(result.Select(a => a.Name), Is.EquivalentTo(new[] { "Lade", "Stald", "Mark" }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas.CountAsync(), Is.EqualTo(3));
    }

    [Test]
    public async Task CreateAreas_IsIdempotent_OnResubmit()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        await sut.CreateAreas(AdhocTestKit.Owner(), property.Id, ["Lade", "Stald"]);
        var second = await sut.CreateAreas(AdhocTestKit.Owner(), property.Id, ["Lade", "Stald"]);

        Assert.That(second, Has.Count.EqualTo(2));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas.CountAsync(), Is.EqualTo(2));
    }

    [Test]
    public async Task CreateAreas_DoesNotCollideWith_RemovedAreaName()
    {
        var property = await CreatePropertyAsync();
        var removed = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await removed.Create(BackendConfigurationPnDbContext!);
        await removed.Delete(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.CreateAreas(AdhocTestKit.Owner(), property.Id, ["Lade"]);

        Assert.That(result.Single().Name, Is.EqualTo("Lade"));
        Assert.That(result.Single().Id, Is.Not.EqualTo(removed.Id));
    }

    [Test]
    public async Task CreateAreas_Throws_ForUnknownProperty()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await sut.CreateAreas(AdhocTestKit.Owner(), 999999, ["Lade"]));
    }

    // --- RenameArea ---

    [Test]
    public async Task RenameArea_Succeeds_AndTrims()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.RenameArea(AdhocTestKit.Owner(), area.Id, "  Maskinhal  ");

        Assert.That(result.Name, Is.EqualTo("Maskinhal"));
        var reloaded = await BackendConfigurationPnDbContext!.AdhocAreas.SingleAsync(a => a.Id == area.Id);
        Assert.That(reloaded.Name, Is.EqualTo("Maskinhal"));
    }

    [Test]
    public async Task RenameArea_Throws_OnDuplicateName_CaseInsensitive()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var other = new AdhocArea { PropertyId = property.Id, Name = "Stald" };
        await other.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await sut.RenameArea(AdhocTestKit.Owner(), area.Id, "stald"));
    }

    [Test]
    public async Task RenameArea_AllowsSameNameOnOtherProperty()
    {
        var property = await CreatePropertyAsync();
        var otherProperty = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var otherArea = new AdhocArea { PropertyId = otherProperty.Id, Name = "Stald" };
        await otherArea.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.RenameArea(AdhocTestKit.Owner(), area.Id, "Stald");

        Assert.That(result.Name, Is.EqualTo("Stald"));
    }

    [Test]
    public async Task RenameArea_Throws_ForUnknownOrRemovedArea()
    {
        var property = await CreatePropertyAsync();
        var removed = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await removed.Create(BackendConfigurationPnDbContext!);
        await removed.Delete(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.RenameArea(AdhocTestKit.Owner(), removed.Id, "Ny"));
        await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.RenameArea(AdhocTestKit.Owner(), 999999, "Ny"));
    }

    [Test]
    public async Task RenameArea_Throws_OnEmptyName()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await sut.RenameArea(AdhocTestKit.Owner(), area.Id, "   "));
    }

    // --- DeleteArea ---

    [Test]
    public async Task DeleteArea_SoftDeletes_AndListAreasStopsReturningIt()
    {
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await sut.DeleteArea(AdhocTestKit.Owner(), area.Id);

        var reloaded = await BackendConfigurationPnDbContext!.AdhocAreas.SingleAsync(a => a.Id == area.Id);
        Assert.That(reloaded.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(await sut.ListAreas(AdhocTestKit.Worker(1), property.Id), Is.Empty);

        // Soft delete must leave a version-history trail (same idiom as
        // Microting.EformBackendConfigurationBase.Tests/AdhocAreaUTest.cs's
        // AdhocArea_Delete_DoesDelete): a Created row from the initial
        // Create() plus a Removed row from the Delete() above.
        var versions = await BackendConfigurationPnDbContext.AdhocAreaVersions
            .Where(v => v.AdhocAreaId == area.Id)
            .OrderBy(v => v.Version)
            .ToListAsync();
        Assert.That(versions, Has.Count.EqualTo(2));
        Assert.That(versions[0].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
        Assert.That(versions[1].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task DeleteArea_LeavesReferencingTasksUntouched()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        BackendConfigurationPnDbContext!.AdhocTasks.Add(new AdhocTaskEntity
        {
            Title = "Task in Lade",
            Description = "d",
            PropertyId = property.Id,
            AreaId = area.Id,
            CreatedByWorkerId = 1,
            WorkflowState = Constants.WorkflowStates.Created,
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        var sut = CreateSut();

        await sut.DeleteArea(AdhocTestKit.Owner(), area.Id);

        var task = await BackendConfigurationPnDbContext.AdhocTasks.SingleAsync();
        Assert.That(task.AreaId, Is.EqualTo(area.Id));
        Assert.That(task.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
    }

    [Test]
    public async Task DeleteArea_Throws_ForUnknownArea()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.DeleteArea(AdhocTestKit.Owner(), 999999));
    }

    // --- Access guard (all three mutations share RequirePropertyAccessAsync) ---

    [Test]
    public async Task AreaMutations_AdmitAdminDashboardIdentity()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var created = await sut.CreateAreas(AdhocTestKit.Owner(), property.Id, ["Lade"]);
        var renamed = await sut.RenameArea(AdhocTestKit.Owner(), created.Single().Id, "Stald");
        await sut.DeleteArea(AdhocTestKit.Owner(), renamed.Id);

        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas
            .CountAsync(a => a.WorkflowState != Constants.WorkflowStates.Removed), Is.EqualTo(0));
    }

    [Test]
    public async Task AreaMutations_DenyNonAdminWorkerZero_MatchingListAreas()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        // Pins RequirePropertyAccessAsync, not a caller: no production caller
        // passes (0, false) since 2026-08-24 (the web passes full access; gRPC
        // rejects an unresolvable identity). The predicate is what keeps the
        // gRPC path property-scoped, so it is asserted directly.

        // CreateAreas already names the propertyId explicitly - nothing to
        // enumerate - so it keeps the plain unauthorized signal.
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.CreateAreas(AdhocTestKit.Worker(0), property.Id, ["Stald"]));

        // RenameArea/DeleteArea are id-only mutations: enumeration hardening
        // means access denial on a real-but-inaccessible area id surfaces as
        // "not found", same as a genuinely unknown id (see
        // AreaMutations_DeniedAccessAndMissingArea_AreIndistinguishable).
        await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.RenameArea(AdhocTestKit.Worker(0), area.Id, "Stald"));
        await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.DeleteArea(AdhocTestKit.Worker(0), area.Id));
    }

    [Test]
    public async Task AreaMutations_DeniedAccessAndMissingArea_AreIndistinguishable()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        // Worker 0 has no access to `property`. Enumeration-hardening intent:
        // a real area id it may not touch and a wholly nonexistent id must
        // throw the exact same exception type, so the response can't be used
        // to tell "exists but denied" apart from "doesn't exist".
        var deniedRename = await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.RenameArea(AdhocTestKit.Worker(0), area.Id, "Stald"));
        var missingRename = await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.RenameArea(AdhocTestKit.Worker(0), 999999, "Stald"));
        Assert.That(deniedRename!.GetType(), Is.EqualTo(missingRename!.GetType()));

        var deniedDelete = await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.DeleteArea(AdhocTestKit.Worker(0), area.Id));
        var missingDelete = await Assert.ThrowsAsync<AdhocAreaNotFoundException>(async () =>
            await sut.DeleteArea(AdhocTestKit.Worker(0), 999999));
        Assert.That(deniedDelete!.GetType(), Is.EqualTo(missingDelete!.GetType()));
    }

    [Test]
    public async Task AreaMutations_AdmitRealWorkerWithPropertyAccess()
    {
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 7);
        var sut = CreateSut();

        var created = await sut.CreateAreas(AdhocTestKit.Worker(7), property.Id, ["Lade"]);
        var renamed = await sut.RenameArea(AdhocTestKit.Worker(7), created.Single().Id, "Stald");
        await sut.DeleteArea(AdhocTestKit.Worker(7), renamed.Id);

        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas
            .CountAsync(a => a.WorkflowState != Constants.WorkflowStates.Removed), Is.EqualTo(0));
    }
}
