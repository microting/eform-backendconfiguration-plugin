#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ControlRules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Part 4b's rule run when a worker completes a round: the old app's recorded completion, and the runner.</summary>
public abstract partial class ControlFollowUpTestBase
{
    /// <summary>
    /// The completion Task 0 recorded (<c>RulesBaselineRecordingTests.Record_CompleteEvent_OldApp</c>): an old app
    /// (no field 11, no request_id) answers the Number above its maximum, the SingleSelect's second option
    /// ("Snavset") and the CheckBox checked, with a comment and no photo.
    /// </summary>
    protected static CompleteEventRequest RecordedOldAppCompletion(DateTime day, SeededRound round)
    {
        var request = new CompleteEventRequest
        {
            EventId = InvariantDigits(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = "Fundet utæt", DoneAtUserModifiable = DayKeyOf(day)
        };
        request.FieldValues.AddRange(new[] { "9,5", "1", "1" }.Select((value, i) =>
            new FieldValueWrite { FieldId = round.FieldIds[i], Value = value }));
        return request;
    }

    /// <summary>
    /// A completion as Task 0 recorded it: the response and the rows written (Cases, FieldValues, Compliances,
    /// PlanningCaseSites), ids as tokens and dates named.
    /// </summary>
    protected async Task<JsonObject> RecordedCompletionJsonAsync(CompleteEventResponse response, SeededRound round)
    {
        var ids = new RowWriter(dates: new DateNamer(Names, Day(1, DayOfWeek.Monday)));
        var json = new JsonObject { ["Response"] = ProtoJson(response, ids) };
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            json["Cases"] = await RowsOfAsync(sdk, sdk.Cases.Where(x => x.Id == round.CaseId), ids);
            json["FieldValues"] = await RowsOfAsync(sdk, sdk.FieldValues.Where(x => x.CaseId == round.CaseId)
                .OrderBy(x => x.FieldId).ThenBy(x => x.Id), ids);
        }

        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            json["Compliances"] = await RowsOfAsync(bc, bc.Compliances.Where(x => x.Id == round.ComplianceId), ids);
        }

        await using (var ip = CreateFreshItemsPlanningDbContext())
        {
            json["PlanningCaseSites"] = await RowsOfAsync(ip, ip.PlanningCaseSites
                .Where(x => x.MicrotingSdkCaseId == round.CaseId).OrderBy(x => x.Id), ids);
        }

        return json;
    }

    /// <summary>
    /// The rule run as DI builds it, in a new request scope: with <paramref name="pluginDbContext"/> the scope's
    /// plugin context is replaced (a test that looks at the context after the run), with
    /// <paramref name="controlFormFields"/> the facts service, with <paramref name="logger"/> the logger.
    /// </summary>
    protected async Task<ControlRuleRunner> RuleRunnerAsync(
        BackendConfigurationPnDbContext? pluginDbContext = null, IControlFormFields? controlFormFields = null,
        ILogger<ControlRuleRunner>? logger = null)
    {
        var sp = await NewSutScopeAsync();
        var db = pluginDbContext ?? sp.GetRequiredService<BackendConfigurationPnDbContext>();
        return new ControlRuleRunner(db, sp.GetRequiredService<IEFormCoreService>(),
            controlFormFields ?? sp.GetRequiredService<IControlFormFields>(),
            logger ?? sp.GetRequiredService<ILogger<ControlRuleRunner>>());
    }
}
