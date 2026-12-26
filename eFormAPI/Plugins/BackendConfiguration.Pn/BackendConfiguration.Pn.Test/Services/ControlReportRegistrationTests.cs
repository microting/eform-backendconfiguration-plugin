#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The monthly updater of saved control reports: one hosted service of the plugin's registrations, and a tick that
/// with the module off never builds the run (nor the renderer, core and archive behind it).
/// </summary>
[TestFixture]
public class ControlReportRegistrationTests
{
    [Test]
    public void Registration_AddsOneHostedService_Idempotent()
    {
        var mine = TimeProvider.System;
        var services = new ServiceCollection();
        services.AddSingleton(mine);
        services.AddBackendConfigurationControlReports();
        services.AddBackendConfigurationControlReports();

        Assert.Multiple(() =>
        {
            Assert.That(services.Count(d => d.ServiceType == typeof(IHostedService)
                                            && d.ImplementationType == typeof(ControlReportMonthlyUpdater)),
                Is.EqualTo(1));
            Assert.That(services.Single(d => d.ServiceType == typeof(TimeProvider)).ImplementationInstance,
                Is.SameAs(mine), "a caller's clock is kept (the registration adds none of its own)");
            Assert.That(services.Where(d => d.ServiceType == typeof(IControlReportMonthlyRun))
                .Select(d => (d.ImplementationType, d.Lifetime)).Distinct(),
                Is.EqualTo(new[] { (typeof(ControlReportMonthlyRun), ServiceLifetime.Transient) }));
        });
    }

    [Test]
    public async Task Tick_SwitchOff_NeverResolvesTheRun()
    {
        var provider = new ThrowingOnRunProvider($"control-report-tick-{Guid.NewGuid():N}");
        var updater = new ControlReportMonthlyUpdater(provider, TimeProvider.System,
            NullLogger<ControlReportMonthlyUpdater>.Instance);

        var ran = await updater.TickAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ran, Is.Zero);
            Assert.That(provider.RunRequests, Is.Zero, "the run is never resolved while the module is off");
            Assert.That(provider.ContextRequests, Is.EqualTo(1), "only the plugin context, for the switch");
            Assert.That(provider.ScopesDisposed, Is.EqualTo(1), "the tick's scope is disposed");
        });
    }

    [Test]
    public async Task Tick_RunFails_LoggedNotThrown()
    {
        var provider = new ThrowingOnRunProvider($"control-report-tick-{Guid.NewGuid():N}", switchOn: true);
        var updater = new ControlReportMonthlyUpdater(provider, TimeProvider.System,
            NullLogger<ControlReportMonthlyUpdater>.Instance);

        Assert.That(await updater.TickAsync(CancellationToken.None), Is.Zero);
        Assert.That(provider.RunRequests, Is.EqualTo(1), "on: the run is resolved (and here throws)");
    }

    /// <summary>
    /// A scope factory whose provider hands out an in-memory plugin context and throws on
    /// <see cref="IControlReportMonthlyRun"/>.
    /// </summary>
    private sealed class ThrowingOnRunProvider(string database, bool switchOn = false)
        : IServiceScopeFactory, IServiceProvider, IServiceScope, IAsyncDisposable
    {
        public int RunRequests;
        public int ContextRequests;
        public int ScopesDisposed;
        private readonly System.Collections.Generic.List<BackendConfigurationPnDbContext> _contexts = [];

        public IServiceScope CreateScope() => this;

        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IControlReportMonthlyRun))
            {
                RunRequests++;
                throw new InvalidOperationException("the run must not be resolved");
            }

            if (serviceType == typeof(BackendConfigurationPnDbContext))
            {
                ContextRequests++;
                var db = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                    .UseInMemoryDatabase(database).Options);
                if (switchOn && !db.PluginConfigurationValues.Any())
                {
                    db.PluginConfigurationValues.Add(new Microting.eFormApi.BasePn.Infrastructure.Database.Entities.PluginConfigurationValue
                    {
                        Name = BackendConfiguration.Pn.Services.ComplianceModule.ComplianceModuleSwitch.SettingName,
                        Value = "true", WorkflowState = "created", CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow, Version = 1
                    });
                    db.SaveChanges();
                }

                _contexts.Add(db);
                return db;
            }

            return null;
        }

        public void Dispose()
        {
            ScopesDisposed++;
            _contexts.ForEach(x => x.Dispose());
            _contexts.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            ScopesDisposed++;
            foreach (var db in _contexts)
            {
                await db.DisposeAsync();
            }

            _contexts.Clear();
        }
    }
}
