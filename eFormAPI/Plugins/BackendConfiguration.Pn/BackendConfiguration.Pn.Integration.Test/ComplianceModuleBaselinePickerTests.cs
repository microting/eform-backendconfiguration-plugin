#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using System.Data.Common;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// A tenant with the compliance module off and no template rows, as every tenant is today: each of the plugin's
/// form lists returns exactly what it returned before the exclusion, compared with the recordings that
/// FieldFrequencyReportBaselineTests made before it (same tenant, same three rounds). The exclusion costs one query.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleBaselinePickerTests : FieldFrequencyTestBase
{
    private readonly ControlTemplateQueryCounter _counter = new();

    [SetUp]
    public async Task ThreeRoundsSwitchedOff()
    {
        Assert.That(await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .AnyAsync(x => x.Name == ComplianceModuleSwitch.SettingName), Is.False, "arrange: no switch row");
        Assert.That(await BackendConfigurationPnDbContext.ControlTemplates.AnyAsync(), Is.False,
            "arrange: no template rows");

        // The same tenant and answers as FieldFrequencyReportBaselineTests, so its recordings apply.
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await CompleteInAppAsync(await RoundAsync(Tue(1)), ("Bemærkning", "Alt i orden; \"æøå\""),
            ("Måleraflæsning", "1234,5"), ("Utæt", "checked"), ("Initialer", "MM"));
        await CompleteInAppAsync(await RoundAsync(Tue(2)), ("Initialer", "MM"));
        await NameRoundsAsync();
    }

    /// <summary>Every plugin context a request gets counts its ControlTemplates queries.</summary>
    protected override void AddServices(IServiceCollection services) =>
        services.AddScoped(_ => new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                    new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure())
                .AddInterceptors(_counter)
                .Options));

    [TestCase("report eforms", "OldReport_GenerateReport")]
    [TestCase("report eforms v2", "OldReport_GenerateReportV2")]
    [TestCase("compliance report eform-columns", "ComplianceReport")]
    public async Task Pickers_ReturnTheSameListAsBefore(string picker, string recording)
    {
        await Recorder.AssertMatchesAsync(await RecordedResultAsync(picker), recording);
    }

    [TestCaseSource(typeof(ComplianceTemplatePickerTests), nameof(ComplianceTemplatePickerTests.Pickers))]
    public async Task Pickers_OneExtraQueryAtMost(string picker)
    {
        _counter.Reset();

        await RecordedResultAsync(picker);

        Assert.That(_counter.Commands, Has.Count.EqualTo(1),
            $"one ControlTemplates query; saw:\n{string.Join("\n", _counter.Commands)}");
        Assert.That(_counter.Commands[0], Does.Contain("`CheckListId`").And.Not.Contain("JOIN"),
            "reads only the indexed CheckListId column");
    }

    /// <summary>The whole result, shaped as the recording it is compared with.</summary>
    private async Task<JsonNode?> RecordedResultAsync(string picker)
    {
        switch (picker)
        {
            case "report eforms":
                return Recorder.Json(await RequestAsync((IBackendConfigurationReportService x) =>
                    x.GenerateReport(OldReportRequest(), isDocx: false)));
            case "report eforms v2":
                return Recorder.Json(await RequestAsync((IBackendConfigurationReportService x) =>
                    x.GenerateReportV2(OldReportRequest(), isDocx: false)));
            case "compliance report eform-columns":
            {
                // The recording holds the report and the details list side by side.
                var report = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                    x.EformColumns(ReportRequest("all")));
                var details = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                    x.Index(ReportRequest("all")));
                return new JsonObject { ["report"] = Recorder.Json(report), ["details"] = Recorder.Json(details) };
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(picker), picker, null);
        }
    }

    private GenerateReportModel OldReportRequest() => new()
    {
        DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
    };

    private sealed class ControlTemplateQueryCounter : DbCommandInterceptor
    {
        private readonly List<string> _commands = [];

        public IReadOnlyList<string> Commands
        {
            get { lock (_commands) return _commands.ToList(); }
        }

        public void Reset()
        {
            lock (_commands) _commands.Clear();
        }

        private void Count(DbCommand command)
        {
            if (command.CommandText.Contains("`ControlTemplates`", StringComparison.Ordinal))
            {
                lock (_commands) _commands.Add(command.CommandText);
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }
}
