#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.PushNotificationService;
using BackendConfiguration.Pn.Test.Services.LiveChanges;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.LiveSync;

[TestFixture]
public class AdhocSilentPushSinkTests
{
    private static readonly AdhocChangeBatch[] Batches =
    [
        new(7, [10, 11], new HashSet<int> { 1, 2 }, AdhocChangeKinds.Changed),
    ];

    private IAdhocPushNotificationService _sender = null!;
    private ServiceProvider _provider = null!;
    private CountingLogger<AdhocSilentPushSink> _logger = null!;
    private AdhocSilentPushSink _sink = null!;

    [SetUp]
    public void SetUp()
    {
        _sender = Substitute.For<IAdhocPushNotificationService>();
        _sender.SendSilentToSiteAsync(Arg.Any<int>(), Arg.Any<IReadOnlyDictionary<string, string>>())
            .Returns(Task.CompletedTask);
        var services = new ServiceCollection();
        services.AddScoped(_ => _sender);
        _provider = services.BuildServiceProvider();
        _logger = new CountingLogger<AdhocSilentPushSink>();
        _sink = new AdhocSilentPushSink(_provider.GetRequiredService<IServiceScopeFactory>(), _logger);
    }

    [TearDown]
    public void TearDown() => _provider.Dispose();

    [Test]
    public async Task Sends_the_plan_through_a_scoped_sender()
    {
        await _sink.PublishAsync(Batches);
        await _sink.WhenIdleAsync();

        foreach (var site in new[] { 1, 2 })
        {
            await _sender.Received(1).SendSilentToSiteAsync(site,
                Arg.Is<IReadOnlyDictionary<string, string>>(d =>
                    d["type"] == "adhoc_changed" && d["task_ids"] == "10,11" && d["property_id"] == "7"));
        }

        Assert.That(_sender.ReceivedCalls().Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task Returns_before_any_send_completes()
    {
        var release = new TaskCompletionSource();
        _sender.SendSilentToSiteAsync(Arg.Any<int>(), Arg.Any<IReadOnlyDictionary<string, string>>())
            .Returns(_ => release.Task);

        var publish = _sink.PublishAsync(Batches);

        Assert.That(publish.IsCompleted, Is.True);
        release.SetResult();
        await _sink.WhenIdleAsync();
        await _sender.Received(2).SendSilentToSiteAsync(Arg.Any<int>(), Arg.Any<IReadOnlyDictionary<string, string>>());
    }

    [Test]
    public async Task A_failing_site_is_logged_and_the_rest_still_go_out()
    {
        _sender.SendSilentToSiteAsync(1, Arg.Any<IReadOnlyDictionary<string, string>>())
            .Returns(_ => Task.FromException(new InvalidOperationException("boom")));

        await _sink.PublishAsync(Batches);
        await _sink.WhenIdleAsync();

        Assert.That(_logger.Warnings, Is.EqualTo(1));
        await _sender.Received(1).SendSilentToSiteAsync(2, Arg.Any<IReadOnlyDictionary<string, string>>());
    }

    [Test]
    public async Task Batches_without_sites_create_no_scope()
    {
        var factory = Substitute.For<IServiceScopeFactory>();
        var sink = new AdhocSilentPushSink(factory, _logger);

        await sink.PublishAsync([new AdhocChangeBatch(7, [10], new HashSet<int>(), AdhocChangeKinds.Changed)]);
        await sink.WhenIdleAsync();

        factory.DidNotReceiveWithAnyArgs().CreateScope();
    }

    [Test]
    public async Task Resolves_the_sender_from_a_scope_it_creates_and_disposes_it()
    {
        var scopeProvider = Substitute.For<IServiceProvider>();
        scopeProvider.GetService(typeof(IAdhocPushNotificationService)).Returns(_sender);
        var scope = Substitute.For<IServiceScope>();
        scope.ServiceProvider.Returns(scopeProvider);
        var factory = Substitute.For<IServiceScopeFactory>();
        factory.CreateScope().Returns(scope);
        var sink = new AdhocSilentPushSink(factory, _logger);

        await sink.PublishAsync(Batches);
        await sink.WhenIdleAsync();

        factory.Received(1).CreateScope();
        scope.Received(1).Dispose();
        await _sender.Received(2).SendSilentToSiteAsync(Arg.Any<int>(), Arg.Any<IReadOnlyDictionary<string, string>>());
    }
}
