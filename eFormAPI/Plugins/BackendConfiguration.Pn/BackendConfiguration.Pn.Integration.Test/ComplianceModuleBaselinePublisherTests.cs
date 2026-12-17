#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using System.Data.Common;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// A tenant with the compliance module off (as every tenant is today): the locked-template publisher, at startup
/// as in a request, reads the flag once and does nothing else. No folder, template, form or tag is created and the
/// SDK is never asked for. These tests never write the flag.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleBaselinePublisherTests : ComplianceModuleTestBase
{
    /// <summary>An SDK core that counts how often it is asked for; asking means the SDK would be queried.</summary>
    private sealed class SpyCoreService : IEFormCoreService
    {
        public int Calls { get; private set; }

        public Task<eFormCore.Core> GetCore()
        {
            Calls++;
            throw new InvalidOperationException("The SDK must not be reached while the module is off");
        }

        public void LogEvent(string appendText) { }

        public void LogException(string appendText) { }
    }

    /// <summary>The embedded templates, counting how often they are read.</summary>
    private sealed class CountingSource : ILockedTemplateSource
    {
        public int Loads { get; private set; }

        public IReadOnlyList<LockedTemplateDefinition> Load()
        {
            Loads++;
            return new EmbeddedLockedTemplateSource().Load();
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

    private static TemplateTranslationFiller Filler() =>
        new((_, _) => throw new InvalidOperationException("nothing is translated while the module is off"),
            NullLogger<TemplateTranslationFiller>.Instance);

    [Test]
    public async Task Publish_Off_ReadsOnlyTheFlag_AndRequestsNoCore()
    {
        var counter = new CommandCounter();
        var core = new SpyCoreService();
        var source = new CountingSource();
        var publisher = new LockedTemplatePublisher(CreatePluginContext(counter), core, new ComplianceFormWriter(),
            Filler(), source);

        var result = await publisher.PublishAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 0, 0, 0)));
            Assert.That(counter.Count, Is.EqualTo(1), "one flag read");
            Assert.That(core.Calls, Is.Zero, "the SDK core was never asked for");
            Assert.That(source.Loads, Is.Zero, "the shipped templates are not even read");
            Assert.That(await IsOnAsync(), Is.False);
            Assert.That(await FlagRowCountAsync(), Is.Zero, "no flag row is written");
        });
    }

    [Test]
    public async Task Startup_Off_CreatesNothing()
    {
        await using var sdk = (await GetCore()).DbContextHelper.GetDbContext();
        var forms = await sdk.CheckLists.CountAsync();
        var tags = await sdk.Tags.CountAsync();
        await using var before = CreateFreshBackendConfigurationDbContext();
        var folders = await before.ControlFolders.CountAsync();
        var templates = await before.ControlTemplates.CountAsync();

        // The startup step as Configure runs it, with the publisher resolved as the plugin registers it.
        var core = new SpyCoreService();
        var services = new ServiceCollection();
        services.AddScoped<BackendConfigurationPnDbContext>(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton<IEFormCoreService>(core);
        services.AddTransient<IComplianceFormWriter, ComplianceFormWriter>();
        services.AddScoped<ITemplateTranslationFiller>(sp =>
            new TemplateTranslationFiller(sp, NullLogger<TemplateTranslationFiller>.Instance));
        services.AddSingleton<ILockedTemplateSource, EmbeddedLockedTemplateSource>();
        services.AddTransient<LockedTemplatePublisher>();
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            EformBackendConfigurationPlugin.PublishLockedTemplatesAtStartup(scope.ServiceProvider);
        }

        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(core.Calls, Is.Zero, "the SDK core was never asked for");
            Assert.That(await after.ControlFolders.CountAsync(), Is.EqualTo(folders), "no ControlFolders");
            Assert.That(await after.ControlTemplates.CountAsync(), Is.EqualTo(templates), "no ControlTemplates");
            Assert.That(await sdk.CheckLists.CountAsync(), Is.EqualTo(forms), "no CheckLists");
            Assert.That(await sdk.Tags.CountAsync(), Is.EqualTo(tags), "no Tags");
            Assert.That(await FlagRowCountAsync(), Is.Zero, "no flag row is written");
        });
    }
}
