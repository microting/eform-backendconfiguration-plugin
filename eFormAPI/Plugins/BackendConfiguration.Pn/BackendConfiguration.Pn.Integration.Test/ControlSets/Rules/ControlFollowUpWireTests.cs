#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Google.Protobuf;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.EventDeployService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's wire with the module on (capability "field_rules"): a field of a control-template form gains unit,
/// limits, decimals, its rules and the markers <c>control</c> / <c>rules_required</c>, in every read that builds
/// fields (ListEvents, GetEvent, the completion echo, a planned round's clone, ListChanges' own read). A field of an
/// ordinary form is sent byte for byte as Task 0 recorded it. The seed is Task 0's
/// (<see cref="ControlFollowUpTestBase.SeedRulesBaselineAsync"/>).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpWireTests : ControlFollowUpTestBase
{
    private const string Folder = "RulesBaseline";

    /// <summary>
    /// The list's deploy pass deploys nothing, so a future round of the control stays without a case (a planned
    /// round); the rounds a test seeds are deployed as usual.
    /// </summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<EventDeployService>();
        services.AddTransient<IEventDeployService>(sp =>
            new ListDeploysNothing(sp.GetRequiredService<EventDeployService>()));
    }

    // ------------------------------------------------------------------ ListEvents, GetEvent, the echo

    [Test]
    public async Task ListEvents_ControlForm_UnitLimitsDecimalsRulesControlRulesRequired()
    {
        var (propertyId, day, template, _) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();

        var listed = await ListEventsFieldsAsync(propertyId, day, template);

        await AssertEnrichedAsync(listed, template);
        var got = await GetEventFieldsAsync(day, template);
        Assert.That(got, Is.EqualTo(listed), "GetEvent sends the same fields as ListEvents");

        // The completion echo, from a rules-aware app. The completed round leaves the calendar's actionable read,
        // so the echo is built without fields, exactly as Task 0 recorded it for an old app
        // (CompleteEvent_OldApp_template.json): enrichment adds nothing to it.
        var request = new CompleteEventRequest
        {
            EventId = Invariant(template.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = template.ComplianceId, MicrotingSdkCaseId = template.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            DoneAtUserModifiable = DayKeyOf(day), RulesAware = true
        };
        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(request, new AdhocCallContext());
        Assert.That(response.Event.Completed, Is.True);
        Assert.That(response.Event.Fields, Is.Empty, "the echo of a completed round carries no fields");
    }

    /// <summary>
    /// The control's CheckBox is shown every week, so the task uses frequencies and a round without a case yet is
    /// listed with a clone of a cased round's fields: the clone is enriched too.
    /// </summary>
    [Test]
    public async Task ListEvents_PlannedRoundWithFrequency_AlsoEnriched()
    {
        var (propertyId, day, template, _) = await SeedRulesBaselineAsync();
        // A weekly rule without a weekday list: the calendar expands it over the whole two-week window.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == template.TaskId)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.RepeatWeekdaysCsv, (string?)null));
        }

        await SwitchOnAsync();
        var next = day.AddDays(7);
        Names.Day(next, "next round day");

        var listed = await (await EventsSutAsync(SiteId)).ListEvents(new ListEventsRequest
        {
            PropertyId = Invariant(propertyId), FromDateKey = DayKeyOf(day), ToDateKey = DayKeyOf(next)
        }, new AdhocCallContext());

        var rounds = listed.Events.Where(x => x.Id == Invariant(template.TaskId))
            .OrderBy(x => x.PlanDayKey, StringComparer.Ordinal).ToList();
        Assert.That(rounds.Select(x => x.PlanDayKey), Is.EqualTo(new[] { DayKeyOf(day), DayKeyOf(next) }));
        var planned = rounds[1];
        Assert.That(planned.MicrotingSdkCaseId, Is.Zero, "the round has no case yet");
        await AssertEnrichedAsync(planned.Fields, template);
        Assert.That(planned.Fields.Select(x => x.Value), Is.All.Empty);
        Assert.That(rounds[0].Fields, Is.EqualTo(planned.Fields.ToList()), "the cased round has the same fields");
    }

    [Test]
    public async Task ListEvents_SwitchOn_OrdinaryForm_EqualsRecording()
    {
        var (propertyId, day, _, ordinary) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();

        var listed = await ListEventsFieldsAsync(propertyId, day, ordinary);

        Assert.That(listed.Select(x => x.Id), Is.EqualTo(ordinary.FieldIds));
        await RecordAsync(ProtoJson(listed), Folder, "ListEvents_Fields_ordinary");
        await RecordAsync(ProtoJson(await GetEventFieldsAsync(day, ordinary)), Folder, "GetEvent_Fields_ordinary");
    }

    // ------------------------------------------------------------------ ListChanges

    /// <summary>ListChanges builds its fields in its own read (C1): the same enrichment, and nothing on an ordinary form.</summary>
    [Test]
    public async Task ListChanges_ControlForm_SameEnrichedFieldsAsListEvents_OrdinaryEqualsRecording()
    {
        var (propertyId, day, template, ordinary) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();

        var changed = await ListChangesFieldsAsync(day, template);

        await AssertEnrichedAsync(changed, template);
        Assert.That(changed, Is.EqualTo(await ListEventsFieldsAsync(propertyId, day, template)));
        var changedOrdinary = await ListChangesFieldsAsync(day, ordinary);
        Assert.That(changedOrdinary.Select(x => x.Id), Is.EqualTo(ordinary.FieldIds));
        await RecordAsync(ProtoJson(changedOrdinary), Folder, "ListChanges_Fields_ordinary");
    }

    /// <summary>
    /// An app that holds a cursor: an occurrence whose row and version stamp are unchanged (and old enough to be
    /// trusted) is not read again, so a control occurrence's row hash covers the rules state. Turning the switch
    /// on, saving one of the template's rules and turning the switch off each send the control occurrence's fields
    /// again; the ordinary occurrence is never sent again, as its hash is today's.
    /// </summary>
    [Test]
    public async Task ListChanges_CursorHeld_SwitchOnRuleSavedSwitchOff_EachSendsControlFieldsAgain()
    {
        var (_, day, template, ordinary) = await SeedRulesBaselineAsync();
        await AgeVersionStampsAsync();

        var snapshot = await ListChangesAsync(day, ByteString.Empty);
        Assert.That(snapshot.Reset, Is.True);
        Assert.That(Upserted(snapshot, template), Is.Not.Null);
        Assert.That(Upserted(snapshot, ordinary), Is.Not.Null);
        var cursor = snapshot.NextCursor;

        // Nothing changed: neither occurrence is sent (the check is not vacuous).
        var unchanged = await ListChangesAsync(day, cursor);
        Assert.That(unchanged.Reset, Is.False);
        Assert.That((Upserted(unchanged, template), Upserted(unchanged, ordinary)), Is.EqualTo(((Event?)null, (Event?)null)));
        cursor = unchanged.NextCursor;

        // (a) The switch turned on.
        await SwitchOnAsync();
        var on = await ListChangesAsync(day, cursor);
        Assert.That(on.Reset, Is.False);
        var enriched = Upserted(on, template);
        Assert.That(enriched, Is.Not.Null, "turning the switch on sends the control fields again");
        await AssertEnrichedAsync(enriched!.Fields, template);
        Assert.That(Upserted(on, ordinary), Is.Null, "an ordinary occurrence hashes as before");
        cursor = on.NextCursor;
        var stable = await ListChangesAsync(day, cursor);
        Assert.That((Upserted(stable, template), Upserted(stable, ordinary)), Is.EqualTo(((Event?)null, (Event?)null)),
            "nothing changed since");
        cursor = stable.NextCursor;

        // (c) One of the template's rules saved, as the template service saves it (an update of the row).
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var rule = await db.FieldRules.SingleAsync(x =>
                x.FieldId == template.FieldIds[0] && x.Condition == FieldRuleCondition.AboveMax
                && x.WorkflowState != Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed);
            rule.Condition = FieldRuleCondition.BelowMin;
            await rule.Update(db);
        }

        var saved = await ListChangesAsync(day, cursor);
        var resent = Upserted(saved, template);
        Assert.That(resent, Is.Not.Null, "a saved rule sends the control fields again");
        Assert.That(resent!.Fields[0].Rules.Select(x => x.Condition), Is.EqualTo(new[] { 5, 3 }));
        Assert.That(Upserted(saved, ordinary), Is.Null);
        cursor = saved.NextCursor;

        // (b) The switch turned off: the fields as Task 0 recorded them.
        await SwitchOffAsync();
        var off = await ListChangesAsync(day, cursor);
        var plain = Upserted(off, template);
        Assert.That(plain, Is.Not.Null, "turning the switch off sends the control fields again");
        await RecordAsync(ProtoJson(plain!.Fields), Folder, "ListChanges_Fields_template");
        Assert.That(Upserted(off, ordinary), Is.Null);
        var offStable = await ListChangesAsync(day, off.NextCursor);
        Assert.That(Upserted(offStable, template), Is.Null, "nothing changed since");
    }

    /// <summary>
    /// The option keys a rule's index counts are the wire's: the SDK's KeyValuePairList join, live options with a
    /// text in the worker's language, in display order. An option without a text in that language is not on the
    /// wire, so it is not counted, and a rule on a later option keeps pointing at the option the app shows. (The
    /// SDK's own CaseRead fails on such a form today, so ListEvents leaves the event out; the facts are therefore
    /// checked at the reader and through <see cref="ControlFieldWire.Apply"/>.)
    /// </summary>
    [Test]
    public async Task ReadAsync_OptionWithoutTextInWorkerLanguage_LaterRulesKeepTheWireIndex()
    {
        var (_, fieldIds) = await SeedControlTemplateAsync(
            new TemplateFieldSeed(FieldTypes.SingleSelect, "Tilstand", Options: ["Ren", "Halvt", "Snavset"],
                Rules:
                [
                    new ComplianceFieldRuleModel
                        { Condition = FieldRuleCondition.Equals, ConditionValue = "1", Action = FieldRuleAction.RequirePhoto },
                    new ComplianceFieldRuleModel
                        { Condition = FieldRuleCondition.Equals, ConditionValue = "3", Action = FieldRuleAction.RequireComment }
                ]));
        int languageId;
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            languageId = await sdk.Sites.Where(x => x.Id == SiteId).Select(x => x.LanguageId).SingleAsync();
            var first = await sdk.FieldOptions.Where(x => x.FieldId == fieldIds[0] && x.Key == "1")
                .Select(x => x.Id).SingleAsync();
            var deleted = await sdk.FieldOptionTranslations
                .Where(x => x.FieldOptionId == first && x.LanguageId == languageId).ExecuteDeleteAsync();
            Assert.That(deleted, Is.EqualTo(1), "the first option loses its text in the worker's language");
        }

        var facts = await RequestAsync((IControlFormFields x) => x.ReadAsync(fieldIds, languageId));
        var fact = facts[fieldIds[0]];
        var field = new FormField { Id = fieldIds[0], FieldType = FieldTypes.SingleSelect };
        ControlFieldWire.Apply(field, fact);

        Assert.That(fact.OptionKeysInDisplayOrder, Is.EqualTo(new[] { "2", "3" }), "the wire's options: Halvt, Snavset");
        Assert.That(field.Rules.Select(x => (x.Action, x.ConditionValue)), Is.EqualTo(new[] { (2, "1") }),
            "key 3 is the second option the app shows; the rule on the option the app does not show is not sent");
    }

    // ------------------------------------------------------------------ GetServerInfo

    [Test]
    public async Task GetServerInfo_SwitchOn_ListsFieldRulesLast()
    {
        await SwitchOnAsync();

        var info = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());

        // Every contract capability in its order, then "field_rules" last.
        Assert.That(info.Capabilities, Is.EqualTo(
            Services.GrpcServices.EventsGrpcService.ContractCapabilities.Append("field_rules")));
        Assert.That(info.Capabilities.Count(x => x == "field_rules"), Is.EqualTo(1));
        Assert.That(info.ContractVersion, Is.EqualTo(2));
    }

    /// <summary>A switch that cannot be read answers as today: Task 0's recording, without "field_rules".</summary>
    [Test]
    public async Task GetServerInfo_SwitchReadThrows_AnswersWithoutFieldRules()
    {
        await SwitchOnAsync();
        var broken = CreateFreshBackendConfigurationDbContext();
        await broken.DisposeAsync();

        var info = await (await EventsSutAsync(SiteId, broken)).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());

        Assert.That(info.Capabilities, Does.Not.Contain("field_rules"));
        await RecordAsync(ProtoJson(info), Folder, "GetServerInfo");
    }

    // ------------------------------------------------------------------ helpers

    private static string Invariant(long number) => number.ToString(CultureInfo.InvariantCulture);

    private async Task<ListChangesResponse> ListChangesAsync(DateTime day, ByteString cursor) =>
        await (await EventsSutAsync(SiteId)).ListChanges(new ListChangesRequest
        {
            Cursor = cursor, FromDateKey = DayKeyOf(day), ToDateKey = DayKeyOf(day)
        }, new AdhocCallContext());

    private static Event? Upserted(ListChangesResponse response, SeededRound round) =>
        response.Changes.Where(x => x.KindCase == ListChange.KindOneofCase.Upserted).Select(x => x.Upserted)
            .SingleOrDefault(x => x.Id == Invariant(round.TaskId));

    /// <summary>
    /// Every stamp an occurrence's version is built from moved an hour back, so a stored occurrence is older than
    /// <see cref="Services.GrpcServices.EventsGrpcService.UnchangedTrustAge"/> and trusted unchanged (as
    /// EventsGrpcListChangesTests ages them).
    /// </summary>
    private async Task AgeVersionStampsAsync()
    {
        var old = DateTime.UtcNow.AddHours(-1);
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.AreaRulePlannings.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
            await bc.CalendarConfigurations.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
            await bc.CalendarOccurrenceExceptions.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
            await bc.AreaRulePlanningFiles.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
            await bc.Compliances.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
        }

        await using (var ip = CreateFreshItemsPlanningDbContext())
        {
            await ip.Plannings.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
        }

        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        await sdk.Cases.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
        await sdk.FieldValues.ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, old));
    }

    /// <summary>
    /// The four fields of <see cref="ControlFollowUpTestBase.RulesBaselineShapes"/> as the switch-on wire sends
    /// them: fields 1-7 as Task 0 recorded them (but no answer is compared), and 10-16 from the template, with the
    /// rule ids of its FieldRules rows.
    /// </summary>
    private async Task AssertEnrichedAsync(IReadOnlyList<FormField> fields, SeededRound round)
    {
        Assert.That(fields.Select(x => x.Id), Is.EqualTo(round.FieldIds));
        List<FieldRule> rows;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var ids = round.FieldIds.ToList();
            rows = await db.FieldRules.AsNoTracking().Where(x => ids.Contains(x.FieldId))
                .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id).ToListAsync();
        }

        int RuleId(int fieldIndex, FieldRuleCondition condition) =>
            rows.Single(x => x.FieldId == round.FieldIds[fieldIndex] && x.Condition == condition).Id;

        var (number, select, checkBox, picture) = (fields[0], fields[1], fields[2], fields[3]);
        Assert.Multiple(() =>
        {
            Assert.That((number.FieldType, number.Required), Is.EqualTo((FieldTypes.Number, true)));
            Assert.That((number.Unit, number.MinValue, number.MaxValue, number.Decimals),
                Is.EqualTo(("°C", "2", "8", 1)));
            Assert.That(number.Rules, Is.EqualTo(new[]
            {
                new FieldRuleWire
                {
                    Id = RuleId(0, FieldRuleCondition.OutsideLimits), Condition = 5, ConditionValue = "",
                    Action = 3
                },
                new FieldRuleWire
                {
                    Id = RuleId(0, FieldRuleCondition.AboveMax), Condition = 4, ConditionValue = "", Action = 1
                }
            }));
            Assert.That(number.HasRulesRequired && number.RulesRequired, Is.True);

            Assert.That(select.Options, Is.EqualTo(new[] { "Ren", "Snavset" }));
            Assert.That(select.Rules, Is.EqualTo(new[]
            {
                // Key "2" ("Snavset") is the second option: index 1, as the app encodes the answer.
                new FieldRuleWire
                {
                    Id = RuleId(1, FieldRuleCondition.Equals), Condition = 1, ConditionValue = "1", Action = 2
                }
            }));
            Assert.That(checkBox.Rules, Is.EqualTo(new[]
            {
                new FieldRuleWire
                {
                    Id = RuleId(2, FieldRuleCondition.Equals), Condition = 1, ConditionValue = "1", Action = 4
                }
            }));
            Assert.That(picture.Rules, Is.Empty);

            foreach (var field in fields)
            {
                Assert.That(field.HasControl && field.Control, Is.True, $"{field.Label} is a control field");
                Assert.That(field.HasRulesRequired, Is.True, $"{field.Label} carries rules_required");
            }

            foreach (var field in new[] { select, checkBox, picture })
            {
                Assert.That(field.RulesRequired, Is.False, $"{field.Label} is not required");
                Assert.That(field.HasUnit || field.HasMinValue || field.HasMaxValue || field.HasDecimals, Is.False,
                    $"{field.Label} is no Number");
            }
        });
    }

    /// <summary>The real deploy service, except that the list's deploy pass deploys nothing.</summary>
    private sealed class ListDeploysNothing(IEventDeployService inner) : IEventDeployService
    {
        public Task EnsureDeployedAsync(string propertyId, IReadOnlyCollection<string> boardIds, string fromDateKey,
            string toDateKey, int sdkSiteId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<EnsureComplianceResult?> EnsureComplianceForOccurrenceAsync(AreaRulePlanning areaRulePlanning,
            DateTime deadline, int sdkSiteId, CancellationToken cancellationToken = default,
            DateTime? originalDate = null) =>
            inner.EnsureComplianceForOccurrenceAsync(areaRulePlanning, deadline, sdkSiteId, cancellationToken,
                originalDate);

        public Task RepairEformForOpenOccurrencesAsync(AreaRulePlanning areaRulePlanning, int oldEformId,
            int newEformId, CancellationToken cancellationToken = default) =>
            inner.RepairEformForOpenOccurrencesAsync(areaRulePlanning, oldEformId, newEformId, cancellationToken);
    }
}
