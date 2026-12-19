#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Data.Common;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// A tenant with the compliance module off (as every tenant is today): the locked-set publisher, at startup as in a
/// request, reads the flag once and does nothing else. No set is created. These tests never write the flag.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselinePublisherTests : ComplianceModuleTestBase
{
    private sealed class CountingSource : ILockedSetSource
    {
        public int Loads { get; private set; }

        public IReadOnlyList<LockedSetDefinition> Load()
        {
            Loads++;
            return new EmbeddedLockedSetSource().Load();
        }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count++;
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Test]
    public async Task Publish_Off_ReadsOnlyTheFlag()
    {
        var counter = new CommandCounter();
        var source = new CountingSource();
        var publisher = new LockedSetPublisher(CreatePluginContext(counter), source);

        var result = await publisher.PublishAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedSetPublishResult(0, 0, 0, [])).Using<LockedSetPublishResult>(
                (a, b) => a.Created == b.Created && a.Updated == b.Updated && a.Skipped == b.Skipped &&
                          a.MissingTemplateKeys.Count == b.MissingTemplateKeys.Count));
            Assert.That(counter.Count, Is.EqualTo(1), "one flag read");
            Assert.That(source.Loads, Is.Zero, "the shipped sets are not even read");
            Assert.That(await IsOnAsync(), Is.False);
            Assert.That(await FlagRowCountAsync(), Is.Zero, "no flag row is written");
        });
    }

    [Test]
    public async Task Startup_Off_CreatesNoSet()
    {
        await using var before = CreateFreshBackendConfigurationDbContext();
        var sets = await before.ControlSets.CountAsync();
        var entries = await before.ControlSetTemplates.CountAsync();

        var services = new ServiceCollection();
        services.AddScoped<BackendConfigurationPnDbContext>(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton<ILockedSetSource, EmbeddedLockedSetSource>();
        services.AddTransient<LockedSetPublisher>();
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            EformBackendConfigurationPlugin.PublishLockedSetsAtStartup(scope.ServiceProvider);
        }

        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await after.ControlSets.CountAsync(), Is.EqualTo(sets), "no ControlSets");
            Assert.That(await after.ControlSetTemplates.CountAsync(), Is.EqualTo(entries), "no ControlSetTemplates");
            Assert.That(await FlagRowCountAsync(), Is.Zero, "no flag row is written");
        });
    }
}
