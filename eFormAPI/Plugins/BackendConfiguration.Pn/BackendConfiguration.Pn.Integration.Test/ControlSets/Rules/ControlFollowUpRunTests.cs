#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldFrequencyUnit = Microting.eForm.Infrastructure.Constants.FieldFrequencyUnit;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b, the rule run when a worker completes a control round (module on): every rule that fires on the stored
/// answers is one <c>ControlRuleHits</c> row, the completion is never refused, and a repeat adds nothing. The
/// form is <see cref="ControlFollowUpTestBase.RulesBaselineShapes"/> unless a test says otherwise: a Number "°C"
/// 2..8 (outside → follow-up, above → photo), a SingleSelect "Ren"/"Snavset" ("Snavset" → comment), a CheckBox
/// (checked → reminder) and a Picture.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpRunTests : ControlFollowUpTestBase
{
    private const int NumberField = 0;
    private const int SelectField = 1;
    private const int CheckBoxField = 2;
    private const int PictureField = 3;

    /// <summary>A running control of <paramref name="shapes"/> (default the baseline's) with its open round, module on.</summary>
    private async Task<(DateTime Day, SeededRound Round)> ControlRoundAsync(params TemplateFieldSeed[] shapes)
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Regelgården");
        var seeded = await SeedControlRoundAsync(propertyId, "Hold Regel",
            shapes.Length == 0 ? RulesBaselineShapes : shapes);
        await SwitchOnAsync();
        return seeded;
    }

    /// <summary>A new app's completion of the round with the answers in field order ("" = not sent).</summary>
    private static CompleteEventRequest Completion(DateTime day, SeededRound round, string comment,
        params string[] values)
    {
        var request = new CompleteEventRequest
        {
            EventId = InvariantDigits(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = comment, DoneAtUserModifiable = DayKeyOf(day), RulesAware = true
        };
        request.FieldValues.AddRange(values.Select((value, i) => (value, i)).Where(x => x.value.Length > 0)
            .Select(x => new FieldValueWrite { FieldId = round.FieldIds[x.i], Value = x.value }));
        return request;
    }

    private static readonly string[] AllFire = ["9,5", "1", "1"];

    /// <summary>What the service and the runner log when a rule run fails.</summary>
    private const string RuleRunFailed = "control rule run";

    private async Task<List<ControlRuleHit>> HitsOfAsync(SeededRound round)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking().Where(x => x.MicrotingSdkCaseId == round.CaseId)
            .OrderBy(x => x.FieldId).ThenBy(x => x.FieldRuleId).ToListAsync();
    }

    /// <summary>The live rule ids of a field, in the template's order.</summary>
    private async Task<IReadOnlyList<int>> RuleIdsOfAsync(int fieldId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.FieldRules.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id).Select(x => x.Id).ToListAsync();
    }

    /// <summary>
    /// Another generation of <paramref name="link"/>'s control on <paramref name="itemPlanningId"/> (a task of its
    /// own unless it is the link's); removed when <paramref name="removed"/>. Returns its id.
    /// </summary>
    private async Task<int> AddGenerationAsync(ControlTaskLink link, int generation, int itemPlanningId,
        bool removed = false)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var added = new ControlTaskLink
        {
            ControlRolloutId = link.ControlRolloutId, PropertyId = link.PropertyId,
            ControlTemplateId = link.ControlTemplateId, PropertyLocationId = link.PropertyLocationId,
            LocationKey = link.LocationKey, Part = link.Part, Generation = generation,
            AreaRulePlanningId = link.AreaRulePlanningId + 100000 + generation, ItemPlanningId = itemPlanningId,
            State = link.State, WrittenCheckListId = link.WrittenCheckListId, WrittenName = link.WrittenName,
            WrittenRepeatType = link.WrittenRepeatType, WrittenRepeatEvery = link.WrittenRepeatEvery,
            WrittenWorkerTagId = link.WrittenWorkerTagId
        };
        await added.Create(db);
        if (removed) await added.Delete(db);
        return added.Id;
    }

    private async Task SetLinkRemovedAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == linkId)
            .ExecuteUpdateAsync(x => x.SetProperty(l => l.WorkflowState, Constants.WorkflowStates.Removed));
    }

    private async Task<ControlTaskLink> TaskLinkOfAsync(SeededRound round)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.AreaRulePlanningId == round.TaskId);
    }

    private static (int FieldId, int RuleId, FieldRuleAction Action, bool EvidenceMissing, string Text) Shape(
        ControlRuleHit hit) => (hit.FieldId, hit.FieldRuleId, hit.Action, hit.EvidenceMissing, hit.Text);

    private async Task<(int, int, FieldRuleAction, bool, string)[]> AllFourAsync(SeededRound round,
        bool photoMissing, bool commentMissing)
    {
        var number = await RuleIdsOfAsync(round.FieldIds[NumberField]);
        var select = await RuleIdsOfAsync(round.FieldIds[SelectField]);
        var checkBox = await RuleIdsOfAsync(round.FieldIds[CheckBoxField]);
        return new[]
        {
            (round.FieldIds[NumberField], number[0], FieldRuleAction.CreateFollowUp, false, "9,5 °C"),
            (round.FieldIds[NumberField], number[1], FieldRuleAction.RequirePhoto, photoMissing, "9,5 °C"),
            (round.FieldIds[SelectField], select[0], FieldRuleAction.RequireComment, commentMissing, "Snavset"),
            (round.FieldIds[CheckBoxField], checkBox[0], FieldRuleAction.SendReminder, false, "Ja")
        }.OrderBy(x => x.Item1).ThenBy(x => x.Item2).ToArray();
    }

    // ------------------------------------------------------------------ hits

    [Test]
    public async Task ControlFollowUpRun_FiredRules_OneHitEach_NeverRefused()
    {
        var (day, round) = await ControlRoundAsync();

        var response = await (await EventsSutAsync(SiteId, ruleConsequences: false)).CompleteEvent(
            Completion(day, round, "", AllFire),
            new AdhocCallContext());

        Assert.That(response.Event.Completed, Is.True, "a missing photo and comment never refuse the completion");
        var hits = await HitsOfAsync(round);
        Assert.That(hits.Select(Shape), Is.EqualTo(await AllFourAsync(round, photoMissing: true, commentMissing: true)));
        var link = await TaskLinkOfAsync(round);
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var propertyId = await bc.Compliances.Where(x => x.Id == round.ComplianceId).Select(x => x.PropertyId)
            .SingleAsync();
        foreach (var hit in hits)
        {
            Assert.That((hit.ControlTaskLinkId, hit.PropertyId, hit.ComplianceId, hit.MicrotingSdkCaseId, hit.Source,
                    hit.AdhocTaskId, hit.RemindOn, hit.WorkflowState),
                Is.EqualTo((link.Id, propertyId, round.ComplianceId, round.CaseId, ControlHitSource.App, (int?)null,
                    (DateTime?)null, Constants.WorkflowStates.Created)));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ControlFollowUpRun_RequirePhotoAndComment_EvidenceMissingWithout_FalseWith(bool withEvidence)
    {
        var (day, round) = await ControlRoundAsync();
        if (withEvidence)
        {
            await UploadPhotoAsync(round, round.FieldIds[PictureField]);
        }

        await (await EventsSutAsync(SiteId)).CompleteEvent(
            Completion(day, round, withEvidence ? "Gulvet er snavset" : "", AllFire), new AdhocCallContext());

        Assert.That((await HitsOfAsync(round)).Select(Shape),
            Is.EqualTo(await AllFourAsync(round, photoMissing: !withEvidence, commentMissing: !withEvidence)));
    }

    /// <summary>The ruling of Task 2: a comment of only spaces is no comment.</summary>
    [Test]
    public async Task ControlFollowUpRun_CommentOfOnlySpaces_CountsAsMissing()
    {
        var (day, round) = await ControlRoundAsync();

        // Inside the limits, "Snavset", the CheckBox not answered (unchecked): only the comment rule fires.
        await (await EventsSutAsync(SiteId)).CompleteEvent(Completion(day, round, "  ", "5", "1"),
            new AdhocCallContext());

        var select = await RuleIdsOfAsync(round.FieldIds[SelectField]);
        Assert.That((await HitsOfAsync(round)).Select(Shape), Is.EqualTo(new[]
        {
            (round.FieldIds[SelectField], select[0], FieldRuleAction.RequireComment, true, "Snavset")
        }));
    }

    /// <summary>
    /// Review Focus 1: frequency leaves the Picture field out of this round. The photo the app sends anyway is kept
    /// on the case (envelope) without a field, so it is no evidence, and the completion still succeeds.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_RequirePhoto_NoPictureFieldInRound_EvidenceMissing()
    {
        var (day, round) = await ControlRoundAsync();
        await (await SdkAsync()).CaseExcludeFields(round.CaseId, [round.FieldIds[PictureField]]);
        await UploadPhotoAsync(round, round.FieldIds[PictureField]);

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(
            Completion(day, round, "Gulvet er snavset", AllFire), new AdhocCallContext());

        Assert.That(response.Event.Completed, Is.True);
        Assert.That((await HitsOfAsync(round)).Select(Shape),
            Is.EqualTo(await AllFourAsync(round, photoMissing: true, commentMissing: false)));
    }

    /// <summary>Review Focus 5: a signature uploaded to its field is a live upload of the case, but no photo.</summary>
    [Test]
    public async Task ControlFollowUpRun_SignatureIsNotPhotoEvidence()
    {
        var (day, round) = await ControlRoundAsync(
            new TemplateFieldSeed(FieldTypes.Number, "Temperatur", Min: "2", Max: "8",
                Rules:
                [
                    new ComplianceFieldRuleModel
                        { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequirePhoto }
                ]),
            new TemplateFieldSeed(FieldTypes.Signature, "Underskrift"),
            // Shown every week, so the control is weekly, as SeedControlRoundAsync needs it.
            new TemplateFieldSeed(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week,
                FrequencyEvery: 1));
        await UploadPhotoAsync(round, round.FieldIds[1]);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            Assert.That(await sdk.FieldValues.CountAsync(x => x.CaseId == round.CaseId
                    && x.FieldId == round.FieldIds[1] && x.UploadedDataId != null
                    && x.WorkflowState != Constants.WorkflowStates.Removed), Is.EqualTo(1),
                "arrange: the signature is stored on its field");
        }

        await (await EventsSutAsync(SiteId)).CompleteEvent(Completion(day, round, "", "9,5"), new AdhocCallContext());

        var photo = await RuleIdsOfAsync(round.FieldIds[0]);
        Assert.That((await HitsOfAsync(round)).Select(Shape), Is.EqualTo(new[]
        {
            (round.FieldIds[0], photo[0], FieldRuleAction.RequirePhoto, true, "9,5")
        }));
    }

    /// <summary>
    /// The old app's completion Task 0 recorded, module on: the response and the rows are the recording's (the
    /// echo of a completed round has no fields, so FormField 10-16 cannot differ), and the hits are written.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_OldApp_NoField11_SucceedsWithTodaysResponse_HitsWritten()
    {
        var (_, day, template, _) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();
        var request = RecordedOldAppCompletion(day, template);
        Assert.That(request.HasRulesAware || request.RequestId.Length > 0, Is.False, "arrange: an old app's request");

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(request, new AdhocCallContext());

        foreach (var field in response.Event.Fields)
        {
            field.ClearUnit();
            field.ClearMinValue();
            field.ClearMaxValue();
            field.ClearDecimals();
            field.Rules.Clear();
            field.ClearControl();
            field.ClearRulesRequired();
        }

        await RecordAsync(await RecordedCompletionJsonAsync(response, template), "RulesBaseline",
            "CompleteEvent_OldApp_template");
        Assert.That((await HitsOfAsync(template)).Select(Shape),
            Is.EqualTo(await AllFourAsync(template, photoMissing: true, commentMissing: false)));
    }

    // ------------------------------------------------------------------ repeats

    /// <summary>A replayed request id runs the rules again (Task 8 finishes there what a crash left) and adds nothing.</summary>
    [Test]
    public async Task ControlFollowUpRun_Replay_AddsNothing()
    {
        var (day, round) = await ControlRoundAsync();
        var runs = new RecordingRuleRunner(await RuleRunnerAsync());
        var request = Completion(day, round, "", AllFire);
        request.RequestId = Guid.NewGuid().ToString();

        var first = await (await EventsSutAsync(SiteId, controlRuleRunner: runs)).CompleteEvent(request,
            new AdhocCallContext());
        var before = await HitsOfAsync(round);
        var replay = await (await EventsSutAsync(SiteId, controlRuleRunner: runs)).CompleteEvent(request,
            new AdhocCallContext());

        Assert.That((first.Replayed, replay.Replayed), Is.EqualTo((false, true)));
        Assert.That(runs.Runs, Is.EqualTo(new[]
        {
            new ControlRuleRun(round.CaseId, round.ComplianceId, ControlHitSource.App),
            new ControlRuleRun(round.CaseId, round.ComplianceId, ControlHitSource.App)
        }), "the completion and its replay each run the rules");
        var after = await HitsOfAsync(round);
        Assert.That(before, Has.Count.EqualTo(4));
        Assert.That(after.Select(x => (x.Id, x.Version, x.UpdatedAt, x.Text)),
            Is.EqualTo(before.Select(x => (x.Id, x.Version, x.UpdatedAt, x.Text))));
    }

    /// <summary>
    /// I5: another request wins the insert of one hit. That hit is skipped and detached, so the shared context
    /// holds nothing Added, and the next save of the same context (the completion's, the office registration's)
    /// succeeds.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_DuplicateHit_Detached_LaterSaveChangesSucceeds()
    {
        var (day, round) = await ControlRoundAsync();
        await (await EventsSutAsync(SiteId, controlRuleRunner: Substitute.For<IControlRuleRunner>()))
            .CompleteEvent(Completion(day, round, "", AllFire), new AdhocCallContext());
        Assert.That(await HitsOfAsync(round), Is.Empty, "arrange: the rules have not run");

        await using var shared = CreateFreshBackendConfigurationDbContext();
        var log = new RecordingLogger<ControlRuleRunner>();
        var runner = await RuleRunnerAsync(shared, logger: log);
        var theirs = 0;
        runner.BeforeInsertAsync = async ours =>
        {
            if (theirs != 0) return;
            await using var other = CreateFreshBackendConfigurationDbContext();
            var hit = new ControlRuleHit
            {
                ControlTaskLinkId = ours.ControlTaskLinkId, PropertyId = ours.PropertyId,
                ComplianceId = ours.ComplianceId, MicrotingSdkCaseId = ours.MicrotingSdkCaseId,
                FieldId = ours.FieldId, FieldRuleId = ours.FieldRuleId, Action = ours.Action, Source = ours.Source,
                EvidenceMissing = ours.EvidenceMissing, Text = "Den anden anmodning"
            };
            await hit.Create(other);
            theirs = hit.Id;
        };

        await runner.RunAsync(new ControlRuleRun(round.CaseId, round.ComplianceId, ControlHitSource.App));

        Assert.That(shared.ChangeTracker.Entries().Where(x => x.State == EntityState.Added), Is.Empty);
        var won = await shared.ControlRuleHits.SingleAsync(x => x.Id == theirs);
        won.UpdatedAt = DateTime.UtcNow;
        await shared.SaveChangesAsync(); // throws if a duplicate were still Added

        var hits = await HitsOfAsync(round);
        Assert.That(hits, Has.Count.EqualTo(4), "one hit per fired rule: the other request's and three of ours");
        Assert.That(hits.Count(x => x.Text == "Den anden anmodning"), Is.EqualTo(1));
        Assert.That(log.Entries.Where(x => x.Level >= LogLevel.Error), Is.Empty);
    }

    /// <summary>
    /// I8: the round was answered offline and its completion written, but its rules did not run (a crash). Before
    /// the app sends it again, the control's link was regenerated (the link removed, the next generation on a new
    /// task), the form version retired and the case retracted. The repeat still runs its rules, on the link of its
    /// own planning.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_OfflineCompletion_LinkRegeneratedAndCaseRetracted_HitsWritten()
    {
        var (day, round) = await ControlRoundAsync();
        var request = Completion(day, round, "Gulvet er snavset", AllFire);
        request.RequestId = Guid.NewGuid().ToString();
        var first = await (await EventsSutAsync(SiteId, controlRuleRunner: Substitute.For<IControlRuleRunner>()))
            .CompleteEvent(request, new AdhocCallContext());
        Assert.That(first.Event.Completed, Is.True);
        Assert.That(await HitsOfAsync(round), Is.Empty, "arrange: the rules did not run");

        var link = await TaskLinkOfAsync(round);
        await SetLinkRemovedAsync(link.Id);
        await AddGenerationAsync(link, link.Generation + 1, link.ItemPlanningId + 100000);

        var root = await RootOfAsync(round);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            await sdk.CheckLists.Where(x => x.Id == root || x.ParentId == root)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.WorkflowState, Constants.WorkflowStates.Removed));
            await sdk.Cases.Where(x => x.Id == round.CaseId)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var repeat = await (await EventsSutAsync(SiteId)).CompleteEvent(request, new AdhocCallContext());

        Assert.That(repeat.Replayed, Is.True);
        var hits = await HitsOfAsync(round);
        Assert.That(hits.Select(Shape), Is.EqualTo(await AllFourAsync(round, photoMissing: true, commentMissing: false)));
        Assert.That(hits.Select(x => x.ControlTaskLinkId), Is.All.EqualTo(link.Id));
    }

    /// <summary>
    /// I8, the first delivery: the link was regenerated (removed, the next generation on a new task) and the case
    /// retracted while the form is still live. The completion stores the answers (it revives the case) and its
    /// rules run on the link of its own planning.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_FirstDelivery_LinkRegeneratedAndCaseRetracted_HitsWritten()
    {
        var (day, round) = await ControlRoundAsync();
        var link = await TaskLinkOfAsync(round);
        await SetLinkRemovedAsync(link.Id);
        await AddGenerationAsync(link, link.Generation + 1, link.ItemPlanningId + 100000);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            await sdk.Cases.Where(x => x.Id == round.CaseId)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(
            Completion(day, round, "Gulvet er snavset", AllFire), new AdhocCallContext());

        Assert.That(response.Event.Completed, Is.True);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            Assert.That(await sdk.FieldValues.Where(x => x.CaseId == round.CaseId
                    && x.FieldId == round.FieldIds[NumberField] && x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Value).ToListAsync(), Is.EqualTo(new[] { "9,5" }), "the answers are stored");
        }

        var hits = await HitsOfAsync(round);
        Assert.That(hits.Select(Shape), Is.EqualTo(await AllFourAsync(round, photoMissing: true, commentMissing: false)));
        Assert.That(hits.Select(x => x.ControlTaskLinkId), Is.All.EqualTo(link.Id));
    }

    /// <summary>
    /// Several links of the round's own planning: a live one wins over removed ones of a later generation; with
    /// none live, the highest generation wins (whatever the order the rows were written in).
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_LinksOfThePlanning_LiveFirst_ThenHighestGeneration()
    {
        var (day, round) = await ControlRoundAsync();
        await (await EventsSutAsync(SiteId, controlRuleRunner: Substitute.For<IControlRuleRunner>()))
            .CompleteEvent(Completion(day, round, "", AllFire), new AdhocCallContext());
        var live = await TaskLinkOfAsync(round);
        // The highest generation is written first, so its id is the lower one.
        var highest = await AddGenerationAsync(live, live.Generation + 2, live.ItemPlanningId, removed: true);
        var middle = await AddGenerationAsync(live, live.Generation + 1, live.ItemPlanningId, removed: true);
        Assert.That(middle, Is.GreaterThan(highest), "arrange: ids do not follow the generations");

        await (await RuleRunnerAsync()).RunAsync(new ControlRuleRun(round.CaseId, round.ComplianceId,
            ControlHitSource.App));
        Assert.That((await HitsOfAsync(round)).Select(x => x.ControlTaskLinkId), Is.All.EqualTo(live.Id),
            "the live link, though removed ones have later generations");

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlRuleHits.Where(x => x.MicrotingSdkCaseId == round.CaseId).ExecuteDeleteAsync();
        }

        await SetLinkRemovedAsync(live.Id);
        await (await RuleRunnerAsync()).RunAsync(new ControlRuleRun(round.CaseId, round.ComplianceId,
            ControlHitSource.App));
        var hits = await HitsOfAsync(round);
        Assert.That(hits, Has.Count.EqualTo(4));
        Assert.That(hits.Select(x => x.ControlTaskLinkId), Is.All.EqualTo(highest), "none live: the highest generation");
    }

    /// <summary>
    /// A photo stored on the Picture field before the round left that field out stays a live value row of the case;
    /// it is no evidence of this round.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_StalePhotoOnLeftOutPictureField_IsNotEvidence()
    {
        var (day, round) = await ControlRoundAsync();
        var picture = round.FieldIds[PictureField];
        await UploadPhotoAsync(round, picture);
        await (await SdkAsync()).CaseExcludeFields(round.CaseId, [picture]);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            // Whatever the exclusion did to it, the stale row and its upload are live.
            await sdk.FieldValues.Where(x => x.CaseId == round.CaseId && x.FieldId == picture && x.UploadedDataId != null)
                .ExecuteUpdateAsync(x => x.SetProperty(v => v.WorkflowState, Constants.WorkflowStates.Created));
            var uploads = sdk.FieldValues.Where(x => x.CaseId == round.CaseId && x.FieldId == picture)
                .Select(x => x.UploadedDataId);
            await sdk.UploadedDatas.Where(u => uploads.Contains(u.Id))
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.WorkflowState, Constants.WorkflowStates.Created));
            Assert.That(await sdk.FieldValues.CountAsync(x => x.CaseId == round.CaseId && x.FieldId == picture
                && x.UploadedDataId != null && x.WorkflowState != Constants.WorkflowStates.Removed), Is.EqualTo(1),
                "arrange: a live photo row on the left-out Picture field");
        }

        await (await EventsSutAsync(SiteId)).CompleteEvent(Completion(day, round, "Gulvet er snavset", AllFire),
            new AdhocCallContext());

        Assert.That((await HitsOfAsync(round)).Select(Shape),
            Is.EqualTo(await AllFourAsync(round, photoMissing: true, commentMissing: false)));
    }

    // ------------------------------------------------------------------ failures

    /// <summary>
    /// A rule run that fails never fails the completion: the service catches a runner that throws, and the runner
    /// itself catches its own failure. Both log identifiers only, never an answer or the comment.
    /// </summary>
    [Test]
    public async Task ControlFollowUpRun_RunnerThrows_CompletionSucceeds_ErrorLoggedWithIdsOnly()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Regelgården");
        var (day, thrown) = await SeedControlRoundAsync(propertyId, "Hold Regel", RulesBaselineShapes);
        var (failingDay, failing) = await SeedControlRoundAsync(propertyId, "Hold Regel 2", RulesBaselineShapes);
        await SwitchOnAsync();
        const string comment = "Fundet utæt ved ventilen";

        // The service: a runner that throws.
        var throwing = Substitute.For<IControlRuleRunner>();
        throwing.RunAsync(Arg.Any<ControlRuleRun>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("the rule run fails (test)")));
        var serviceLog = new RecordingLogger<EventsGrpcService>();
        var response = await (await EventsSutAsync(SiteId, controlRuleRunner: throwing, logger: serviceLog))
            .CompleteEvent(Completion(day, thrown, comment, AllFire), new AdhocCallContext());

        Assert.That(response.Event.Completed, Is.True);
        AssertLoggedWithIdsOnly(serviceLog.Entries, thrown);

        // The runner: its facts read fails.
        var facts = Substitute.For<IControlFormFields>();
        facts.IsControlFormAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
        facts.ReadAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int>(), Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyDictionary<int, ControlFieldFacts>>(
                new InvalidOperationException("the facts read fails (test)")));
        var runnerLog = new RecordingLogger<ControlRuleRunner>();
        var quietLog = new RecordingLogger<EventsGrpcService>();
        var failed = await (await EventsSutAsync(SiteId,
                controlRuleRunner: await RuleRunnerAsync(controlFormFields: facts, logger: runnerLog), logger: quietLog))
            .CompleteEvent(Completion(failingDay, failing, comment, AllFire), new AdhocCallContext());

        Assert.That(failed.Event.Completed, Is.True);
        AssertLoggedWithIdsOnly(runnerLog.Entries, failing);
        Assert.That(quietLog.Entries.Where(x => x.Message.Contains(RuleRunFailed, StringComparison.Ordinal)),
            Is.Empty, "the runner never throws, so the service has nothing to log");
        Assert.That(await HitsOfAsync(thrown), Is.Empty);
        Assert.That(await HitsOfAsync(failing), Is.Empty);

        void AssertLoggedWithIdsOnly(List<(LogLevel Level, string Message)> entries, SeededRound round)
        {
            var failures = entries.Where(x => x.Message.Contains(RuleRunFailed, StringComparison.Ordinal)).ToList();
            Assert.That(failures.Select(x => x.Level), Is.EqualTo(new[] { LogLevel.Error }),
                string.Join("\n", entries.Select(x => x.Message)));
            Assert.That(failures[0].Message, Does.Contain($"case {InvariantDigits(round.CaseId)}")
                .And.Contain($"compliance {InvariantDigits(round.ComplianceId)}"));
            foreach (var value in new[] { comment, "9,5", "Snavset", "Mads Medarbejder" })
            {
                Assert.That(failures[0].Message, Does.Not.Contain(value));
            }
        }
    }

    /// <summary>Passes every run on to the real runner and keeps what it was asked.</summary>
    private sealed class RecordingRuleRunner(IControlRuleRunner inner) : IControlRuleRunner
    {
        private readonly ConcurrentQueue<ControlRuleRun> _runs = new();

        public IReadOnlyList<ControlRuleRun> Runs => _runs.ToList();

        public Task RunAsync(ControlRuleRun run, CancellationToken ct = default)
        {
            _runs.Enqueue(run);
            return inner.RunAsync(run, ct);
        }
    }
}
