#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceCleanup;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;

/// <summary>
/// A tenant without controls (the switch never set, no part 3 row) sees nothing of the clean-up and of the report
/// pickers' control exclusion: the property delete adds one tagged probe query and returns, the rows it changes are
/// Task 0's recording, and the report pickers answer Task 0's recording without touching a part 3 table. The fixture
/// inherits Task 0's, so it has the same three properties and compares with the same files; its inherited tests run
/// again, now with the clean-up registered and every command of the plugin context logged.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineCleanupTests : ControlSetsBaselineRecordingTests
{
    private const string Folder = "ControlSetsBaseline";
    private const string Probe = "control-cleanup-probe";
    private const string Outsider = "BackendConfiguration.Pn.Integration.Test.SomeOtherTests";

    private readonly CommandLog _commands = new();
    private IBackendConfigurationTaskWizardService _wizard = null!;
    private IComplianceTemplateService _templates = null!;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        _wizard = Substitute.For<IBackendConfigurationTaskWizardService>();
        _templates = Substitute.For<IComplianceTemplateService>();
        services.AddScoped(_ => new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure())
            .AddInterceptors(_commands).Options));
        services.AddTransient<IControlCleanupService>(sp =>
        {
            var user = Substitute.For<IUserService>();
            user.UserId.Returns(1);
            return new ControlCleanupService(sp.GetRequiredService<BackendConfigurationPnDbContext>(), _wizard, _templates,
                user, TestContextLogger<ControlCleanupService>.Instance);
        });
        services.AddTransient(sp =>
        {
            var user = Substitute.For<IUserService>();
            user.UserId.Returns(1);
            return new BackendConfigurationPropertiesService(sp.GetRequiredService<IEFormCoreService>(), user,
                sp.GetRequiredService<BackendConfigurationPnDbContext>(), sp.GetRequiredService<IBackendConfigurationLocalizationService>(),
                sp.GetRequiredService<ItemsPlanningPnDbContext>(),
                Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
                TestContextLogger<BackendConfigurationPropertiesService>.Instance, Substitute.For<ITailBiteSetupService>(),
                sp.GetRequiredService<IControlCleanupService>());
        });
    }

    private Task<int> PropertyOfAsync(string name) =>
        // The fixture's tests share one database, and each SetUp makes a new property of the name: the newest live one is ours.
        BackendConfigurationPnDbContext!.Properties
            .Where(x => x.Name == name && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed)
            .OrderByDescending(x => x.Id).Select(x => x.Id).FirstAsync();

    [Test]
    public async Task Delete_WithoutControls_OneProbeQuery_ThenReturns()
    {
        var p3 = await PropertyOfAsync("Sydgården");
        _commands.Clear();

        var result = await RequestAsync((BackendConfigurationPropertiesService x) => x.Delete(p3));

        Assert.That(result.Success, Is.True, result.Message);
        var statements = _commands.Statements;
        Assert.That(statements.Count(x => x.Contains($"-- {Probe}")), Is.EqualTo(1), "exactly one probe");
        Assert.That(statements.Where(x => !x.Contains($"-- {Probe}") && NewTableGuard.IsOffence(x, Outsider)), Is.Empty,
            "no other statement on a part 3 table");
        await _wizard.DidNotReceiveWithAnyArgs().DeleteTaskDeferredRetraction(default);
        await _templates.DidNotReceiveWithAnyArgs().DeleteAsync(default);
    }

    [Test]
    public async Task Delete_WithoutControls_RowDiffEqualsRecording()
    {
        var p3 = await PropertyOfAsync("Sydgården");
        var writer = new RowWriter(raw: true, new DateNamer(Names, Day(1, DayOfWeek.Monday)));
        var before = await ReadRowsAsync(writer);

        var result = await RequestAsync((BackendConfigurationPropertiesService x) => x.Delete(p3));
        Assert.That(result.Success, Is.True, result.Message);

        var after = await ReadRowsAsync(writer);
        var changed = new JsonObject();
        foreach (var table in before.Keys.Order(StringComparer.Ordinal))
        {
            var (was, now) = (before[table], after[table]);
            var added = now.Where(x => !was.ContainsKey(x.Key)).Select(x => x.Value).ToArray();
            var removed = was.Where(x => !now.ContainsKey(x.Key)).Select(x => x.Value).ToArray();
            var edited = now.Where(x => was.TryGetValue(x.Key, out var old) && old.ToJsonString() != x.Value.ToJsonString())
                .Select(x => (JsonNode)new JsonObject { ["before"] = was[x.Key].DeepClone(), ["after"] = x.Value.DeepClone() })
                .ToArray();
            if (added.Length + removed.Length + edited.Length == 0) continue;

            changed[table] = new JsonObject
            {
                ["added"] = new JsonArray(added.Select(x => x.DeepClone()).ToArray()),
                ["removed"] = new JsonArray(removed.Select(x => x.DeepClone()).ToArray()),
                ["edited"] = new JsonArray(edited)
            };
        }

        await ControlSetsRecording.AssertAsync(new RowWriter().Tokenise(changed), Folder, "PropertyDeleteRowDiff");
    }

    /// <summary>Every row of every plugin and items planning table, as Task 0's row diff reads them (its reader is private).</summary>
    private async Task<Dictionary<string, SortedDictionary<long, JsonNode>>> ReadRowsAsync(RowWriter writer)
    {
        var tables = new Dictionary<string, SortedDictionary<long, JsonNode>>();
        await using var pn = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        foreach (var context in new DbContext[] { pn, ip })
        {
            context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            var set = typeof(DbContext).GetMethods()
                .Single(x => x.Name == "Set" && x.GetParameters().Length == 0 && x.IsGenericMethodDefinition);
            foreach (var type in context.Model.GetEntityTypes().Where(x => !x.IsOwned()).OrderBy(x => x.GetTableName(), StringComparer.Ordinal))
            {
                var key = type.FindPrimaryKey()!.Properties.Single().Name;
                var rows = new SortedDictionary<long, JsonNode>();
                foreach (var entity in (System.Collections.IEnumerable)set.MakeGenericMethod(type.ClrType).Invoke(context, null)!)
                {
                    var id = Convert.ToInt64(context.Entry(entity).Property(key).CurrentValue);
                    rows.Add(id, writer.Row(context, entity));
                }

                tables[$"{(context == pn ? "plugin" : "items planning")}: {type.GetTableName()}"] = rows;
            }
        }

        return tables;
    }

    [Test]
    public async Task ReportPickers_EqualRecording_NoLinkQuery()
    {
        _commands.Clear();
        var oldReport = await RequestAsync((IBackendConfigurationReportService x) => x.GenerateReport(
            new GenerateReportModel
            {
                DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
            }, isDocx: false));
        var columns = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));

        var statements = _commands.Statements;
        Assert.That(statements.Where(x => NewTableGuard.IsOffence(x, Outsider)), Is.Empty,
            "no statement on a part 3 table, ControlTaskLinks above all");
        Assert.That(statements.Count(x => x.Contains("ControlTemplates")), Is.AtMost(2), "one read of the template forms per picker");
        await ControlSetsRecording.AssertAsync(
            new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday)).Json(
                new Dictionary<string, object?> { ["GenerateReport"] = oldReport, ["EformColumns"] = columns }),
            Folder, "ReportPickers");
    }

    /// <summary>Keeps the text of every command a context runs.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _statements = new();

        public IReadOnlyList<string> Statements => _statements.ToArray();

        public void Clear() => _statements.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            _statements.Enqueue(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            _statements.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            _statements.Enqueue(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _statements.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result)
        {
            _statements.Enqueue(command.CommandText);
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            _statements.Enqueue(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
