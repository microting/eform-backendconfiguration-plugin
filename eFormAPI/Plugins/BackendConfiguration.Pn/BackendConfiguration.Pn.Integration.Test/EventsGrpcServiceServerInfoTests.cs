// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Integration.Test;

using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using GrpcCore = global::Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using NSubstitute;
using NUnit.Framework;

/// <summary>
/// GetServerInfo carries the per-customer minimum app versions. No database is
/// needed: the handshake only resolves the site and reads the plugin settings.
/// </summary>
[TestFixture]
public class EventsGrpcServiceServerInfoTests
{
    private static EventsGrpcService MakeService(BackendConfigurationBaseSettings settings)
    {
        var siteResolver = Substitute.For<IGrpcSiteResolver>();
        siteResolver.GetSdkSiteIdAsync().Returns(Task.FromResult(1));

        var options = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        options.Value.Returns(settings);

        return new EventsGrpcService(
            Substitute.For<IBackendConfigurationCalendarService>(),
            Substitute.For<IBackendConfigurationPropertiesService>(),
            Substitute.For<IBackendConfigurationUserPropertyAccess>(),
            siteResolver,
            null,
            null,
            null,
            Substitute.For<IEventDeployService>(),
            NullLogger<EventsGrpcService>.Instance,
            appSettings: options);
    }

    [Test]
    public async Task GetServerInfo_AdvertisesAppVersionPolicy()
    {
        var info = await MakeService(new BackendConfigurationBaseSettings())
            .GetServerInfo(new GetServerInfoRequest(), new TestServerCallContext());

        Assert.That(info.Capabilities, Does.Contain("app_version_policy"));
        Assert.That(info.ContractVersion, Is.EqualTo(2));
    }

    [Test]
    public async Task GetServerInfo_AdvertisesEntityLists()
    {
        var info = await MakeService(new BackendConfigurationBaseSettings())
            .GetServerInfo(new GetServerInfoRequest(), new TestServerCallContext());

        Assert.That(info.Capabilities, Does.Contain("entity_lists"));
        Assert.That(info.ContractVersion, Is.EqualTo(2));
    }

    [Test]
    public async Task GetServerInfo_EmptySettings_ReturnsEmptyMinimums()
    {
        var info = await MakeService(new BackendConfigurationBaseSettings())
            .GetServerInfo(new GetServerInfoRequest(), new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(info.MinAppVersionAndroid, Is.EqualTo(""));
            Assert.That(info.MinAppVersionIos, Is.EqualTo(""));
        });
    }

    [Test]
    public async Task GetServerInfo_NullSettingValues_ReturnEmptyMinimums()
    {
        var info = await MakeService(new BackendConfigurationBaseSettings
            {
                MinAppVersionAndroid = null,
                MinAppVersionIos = null
            })
            .GetServerInfo(new GetServerInfoRequest(), new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(info.MinAppVersionAndroid, Is.EqualTo(""));
            Assert.That(info.MinAppVersionIos, Is.EqualTo(""));
        });
    }

    [Test]
    public async Task GetServerInfo_ReturnsConfiguredMinimums()
    {
        var info = await MakeService(new BackendConfigurationBaseSettings
            {
                MinAppVersionAndroid = "4.1.28",
                MinAppVersionIos = "4.1.27"
            })
            .GetServerInfo(new GetServerInfoRequest(), new TestServerCallContext());

        Assert.Multiple(() =>
        {
            Assert.That(info.MinAppVersionAndroid, Is.EqualTo("4.1.28"));
            Assert.That(info.MinAppVersionIos, Is.EqualTo("4.1.27"));
        });
    }

    private sealed class TestServerCallContext : GrpcCore.ServerCallContext
    {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test-peer";
        protected override System.DateTime DeadlineCore => System.DateTime.MaxValue;
        protected override GrpcCore.Metadata RequestHeadersCore { get; } = new();
        protected override System.Threading.CancellationToken CancellationTokenCore => System.Threading.CancellationToken.None;
        protected override GrpcCore.Metadata ResponseTrailersCore { get; } = new();
        protected override GrpcCore.Status StatusCore { get; set; }
        protected override GrpcCore.WriteOptions WriteOptionsCore { get; set; }
        protected override GrpcCore.AuthContext AuthContextCore { get; } =
            new(string.Empty, new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<GrpcCore.AuthProperty>>());

        protected override GrpcCore.ContextPropagationToken CreatePropagationTokenCore(GrpcCore.ContextPropagationOptions options)
            => throw new System.NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(GrpcCore.Metadata responseHeaders) => Task.CompletedTask;
    }
}
