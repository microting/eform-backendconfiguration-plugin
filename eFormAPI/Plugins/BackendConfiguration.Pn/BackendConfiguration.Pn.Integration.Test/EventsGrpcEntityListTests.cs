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

namespace BackendConfiguration.Pn.Integration.Test;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
// Fully qualify Grpc.Core: the generated BackendConfiguration.Pn.Grpc.*
// namespace shadows the short name inside this test namespace.
using GrpcCore = global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;
using SdkEntityGroup = Microting.eForm.Infrastructure.Data.Entities.EntityGroup;
using SdkEntityItem = Microting.eForm.Infrastructure.Data.Entities.EntityItem;

/// <summary>
/// <see cref="EventsGrpcService.GetEntityList"/>: one entity list, looked up
/// by the group's <c>MicrotingUid</c> (what <c>FormField.entity_group_id</c>
/// carries), items as local <c>EntityItems.Id</c>, with a version stamp.
/// The fixture database is shared between tests, so every test seeds its own
/// group under a fresh MicrotingUid.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class EventsGrpcEntityListTests : TestBaseSetup
{
    private static int _nextMicrotingUid = 424200;

    private sealed record Seeded(SdkEntityGroup Group, int MicrotingUid, int AlphaId, int BetaId, int CharlieId);

    private sealed class TestServerCallContext : GrpcCore.ServerCallContext
    {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test-peer";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override GrpcCore.Metadata RequestHeadersCore { get; } = new();
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override GrpcCore.Metadata ResponseTrailersCore { get; } = new();
        protected override GrpcCore.Status StatusCore { get; set; }
        protected override GrpcCore.WriteOptions? WriteOptionsCore { get; set; }

        protected override GrpcCore.AuthContext AuthContextCore { get; } =
            new(string.Empty, new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<GrpcCore.AuthProperty>>());

        protected override GrpcCore.ContextPropagationToken CreatePropagationTokenCore(
            GrpcCore.ContextPropagationOptions? options) => throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(GrpcCore.Metadata responseHeaders)
            => Task.CompletedTask;
    }

    private async Task<EventsGrpcService> MakeServiceAsync(IGrpcSiteResolver? siteResolver = null)
    {
        if (siteResolver == null)
        {
            siteResolver = Substitute.For<IGrpcSiteResolver>();
            siteResolver.GetSdkSiteIdAsync().Returns(Task.FromResult(1));
        }

        var coreHelper = Substitute.For<IEFormCoreService>();
        var core = await GetCore();
        coreHelper.GetCore().Returns(core);

        return new EventsGrpcService(
            Substitute.For<IBackendConfigurationCalendarService>(),
            Substitute.For<IBackendConfigurationPropertiesService>(),
            Substitute.For<IBackendConfigurationUserPropertyAccess>(),
            siteResolver,
            coreHelper,
            BackendConfigurationPnDbContext,
            ItemsPlanningPnDbContext,
            Substitute.For<IEventDeployService>(),
            NullLogger<EventsGrpcService>.Instance);
    }

    /// <summary>
    /// A group whose MicrotingUid differs from its local Id, with Charlie
    /// (DisplayIndex 0), Alpha and Beta (DisplayIndex 1) active, plus one
    /// Removed and one FailedToSync item that must never be served.
    /// </summary>
    private async Task<Seeded> SeedGroupAsync()
    {
        var db = MicrotingDbContext!;
        var microtingUid = Interlocked.Increment(ref _nextMicrotingUid);

        var group = new SdkEntityGroup
        {
            MicrotingUid = microtingUid.ToString(),
            Name = $"Pumps {Guid.NewGuid()}",
            Type = Constants.FieldTypes.EntitySelect
        };
        await group.Create(db);
        Assume.That(group.Id, Is.Not.EqualTo(microtingUid), "the test needs local Id != MicrotingUid");

        async Task<SdkEntityItem> Item(string name, int displayIndex)
        {
            var item = new SdkEntityItem
            {
                EntityGroupId = group.Id,
                Name = name,
                Description = $"{name} description",
                DisplayIndex = displayIndex,
                EntityItemUid = Guid.NewGuid().ToString("N")[..20]
            };
            await item.Create(db);
            return item;
        }

        var charlie = await Item("Charlie", 0);
        var alpha = await Item("Alpha", 1);
        var beta = await Item("Beta", 1);

        var removed = await Item("Removed item", 0);
        await removed.Delete(db);

        var failed = await Item("Failed item", 0);
        failed.WorkflowState = Constants.WorkflowStates.FailedToSync;
        await failed.Update(db);

        return new Seeded(group, microtingUid, alpha.Id, beta.Id, charlie.Id);
    }

    [Test]
    public async Task GetEntityList_ByMicrotingUid_ReturnsActiveItemsInOrder()
    {
        var seeded = await SeedGroupAsync();
        var service = await MakeServiceAsync();

        var response = await service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid },
            new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(response.NotModified, Is.False);
            Assert.That(response.Items.Select(i => i.Name),
                Is.EqualTo(new[] { "Charlie", "Alpha", "Beta" }));
            Assert.That(response.Items.Select(i => i.Id),
                Is.EqualTo(new[] { seeded.CharlieId, seeded.AlphaId, seeded.BetaId }));
            Assert.That(response.Items[1].Description, Is.EqualTo("Alpha description"));
            Assert.That(response.Items.Select(i => i.DisplayIndex), Is.EqualTo(new[] { 0, 1, 1 }));
            Assert.That(response.Version, Does.StartWith("3:"));
        });
    }

    [Test]
    public async Task GetEntityList_LocalIdDoesNotMatch_NotFound()
    {
        var seeded = await SeedGroupAsync();
        var localIdText = seeded.Group.Id.ToString();
        Assume.That(
            await MicrotingDbContext!.EntityGroups.AnyAsync(g => g.MicrotingUid == localIdText),
            Is.False,
            "another seeded group happens to carry this MicrotingUid");
        var service = await MakeServiceAsync();

        var ex = await Assert.ThrowsAsync<GrpcCore.RpcException>(() => service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.Group.Id },
            new TestServerCallContext()));

        Assert.That(ex!.StatusCode, Is.EqualTo(GrpcCore.StatusCode.NotFound));
    }

    [Test]
    public async Task GetEntityList_RemovedGroup_NotFound()
    {
        var seeded = await SeedGroupAsync();
        await seeded.Group.Delete(MicrotingDbContext!);
        var service = await MakeServiceAsync();

        var ex = await Assert.ThrowsAsync<GrpcCore.RpcException>(() => service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid },
            new TestServerCallContext()));

        Assert.That(ex!.StatusCode, Is.EqualTo(GrpcCore.StatusCode.NotFound));
    }

    [Test]
    public async Task GetEntityList_KnownVersionEqual_NotModifiedNoItems()
    {
        var seeded = await SeedGroupAsync();
        var service = await MakeServiceAsync();
        var first = await service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid },
            new TestServerCallContext());

        var second = await service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid, KnownVersion = first.Version },
            new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(second.NotModified, Is.True);
            Assert.That(second.Items, Is.Empty);
            Assert.That(second.Version, Is.EqualTo(first.Version));
        });
    }

    [Test]
    public async Task GetEntityList_ItemRemoved_VersionChanges()
    {
        var seeded = await SeedGroupAsync();
        var service = await MakeServiceAsync();
        var first = await service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid },
            new TestServerCallContext());

        var alpha = await MicrotingDbContext!.EntityItems.SingleAsync(i => i.Id == seeded.AlphaId);
        await alpha.Delete(MicrotingDbContext);

        var second = await service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid, KnownVersion = first.Version },
            new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(second.NotModified, Is.False);
            Assert.That(second.Version, Is.Not.EqualTo(first.Version));
            Assert.That(second.Items.Select(i => i.Name), Is.EqualTo(new[] { "Charlie", "Beta" }));
        });
    }

    [Test]
    public async Task GetEntityList_UnauthenticatedCaller_Rejected()
    {
        var seeded = await SeedGroupAsync();
        var siteResolver = Substitute.For<IGrpcSiteResolver>();
        siteResolver.GetSdkSiteIdAsync().ThrowsAsync(
            new GrpcCore.RpcException(new GrpcCore.Status(GrpcCore.StatusCode.Unauthenticated, "no site")));
        var service = await MakeServiceAsync(siteResolver);

        var ex = await Assert.ThrowsAsync<GrpcCore.RpcException>(() => service.GetEntityList(
            new GetEntityListRequest { EntityGroupId = seeded.MicrotingUid },
            new TestServerCallContext()));

        Assert.That(ex!.StatusCode, Is.EqualTo(GrpcCore.StatusCode.Unauthenticated));
    }
}
