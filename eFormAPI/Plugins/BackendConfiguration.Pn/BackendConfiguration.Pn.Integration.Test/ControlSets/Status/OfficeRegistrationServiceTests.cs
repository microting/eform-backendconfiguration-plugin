#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Errors = BackendConfiguration.Pn.Services.ComplianceOfficeRegistration.ComplianceOfficeRegistrationErrors;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// "Udfør fra kontoret" (p4s4) with the module switched on: the office registers a round on behalf of a worker
/// through the compliance page's own completion, the registrar lands only in the new table, and each deviation
/// becomes one follow-up assigned to the worker. "Today" is pinned (<see cref="Today"/>); every round is dated
/// relative to it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class OfficeRegistrationServiceTests : ComplianceStatusTestBase
{
    /// <summary>A Wednesday, well in the past.</summary>
    private static readonly DateTime Today = new(2025, 2, 12, 0, 0, 0, DateTimeKind.Utc);

    private const string Registrar = "Ole Kontor";

    /// <summary>A person named in the office's notes: free text that must never reach Sentry or the log.</summary>
    private const string PersonInNotes = "Jens Hansen";

    private const string SecretDeviationNote = "Hemmelig note om " + PersonInNotes + " 4711";

    private const string RegistrationNote = "Ringet til " + PersonInNotes;

    private static DateTime D(int month, int day) => new(2025, month, day, 0, 0, 0, DateTimeKind.Utc);

    private sealed record OfficeControl(int LinkId, int PlanningId, string Name);

    [SetUp]
    public async Task OfficeTenant()
    {
        await UseRecordedAdhocSettingsAsync();
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        await RequestAsync((IUserService user) =>
        {
            user.GetCurrentUserFullName().Returns(Task.FromResult(Registrar));
            return Task.FromResult(0);
        });
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// A running control on the tenant's property whose template has a required number "Aflæst" (unit and limits),
    /// a required picture "Foto" and an optional text "Bemærkning".
    /// </summary>
    private async Task<OfficeControl> ControlAsync()
    {
        var name = $"Vandkontrol {Guid.NewGuid():N}"[..20];
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = name, Type = ControlTemplateType.ScheduledControl
        }));
        Assert.That(created.Success, Is.True, created.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
        model.Fields =
        [
            Field(FieldTypes.Number, "Aflæst", required: true, unit: "m³", min: "0", max: "10", decimals: 1),
            Field(FieldTypes.Picture, "Foto", required: true),
            Field(FieldTypes.Text, "Bemærkning")
        ];
        var saved = await TemplatesAsync(x => x.UpdateAsync(model.Id, model));
        Assert.That(saved.Success, Is.True, saved.Message);

        var group = await SeedWorkerTagAsync($"Hold {name}", PropertyId, SiteId);
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, created.Model, group);
        return new OfficeControl(linkId, planningId, name);
    }

    private ComplianceFieldModel Field(string type, string label, bool required = false, string? unit = null,
        string? min = null, string? max = null, int? decimals = null) => new()
    {
        FieldType = type, Required = required, UnitName = unit, MinValue = min, MaxValue = max,
        DecimalCount = decimals,
        Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = label }]
    };

    /// <summary>The case's fields by Danish label.</summary>
    private async Task<Dictionary<string, int>> FieldIdsAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var checkListId = await sdk.Cases.Where(x => x.Id == caseId).Select(x => x.CheckListId).SingleAsync();
        return await (from field in sdk.Fields
                      join page in sdk.CheckLists on field.CheckListId equals page.Id
                      join text in sdk.FieldTranslations on field.Id equals text.FieldId
                      where page.ParentId == checkListId && text.LanguageId == DanishLanguageId
                      select new { text.Text, field.Id })
            .ToDictionaryAsync(x => x.Text, x => x.Id);
    }

    private Task<T> OfficeAsync<T>(Func<IComplianceOfficeRegistrationService, Task<T>> call,
        Func<Task>? beforeReply = null, Action<ComplianceOfficeRegistrationService>? configure = null) =>
        RequestAsync((IComplianceOfficeRegistrationService x) =>
        {
            var service = (ComplianceOfficeRegistrationService)x;
            service.UtcNow = () => Today.AddHours(10);
            service.BeforeReply = beforeReply;
            configure?.Invoke(service);
            return call(x);
        });

    private async Task<OfficeRegistrationResultModel> RegisterAsync(int complianceId, OfficeRegistrationModel model)
    {
        var answer = await OfficeAsync(x => x.RegisterAsync(complianceId, model, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    private static async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys);
        }

        Assert.Fail("the call was not refused");
        return default;
    }

    private OfficeRegistrationModel Body(int? siteId = null, DateTime? doneDate = null,
        params OfficeRegistrationAnswerModel[] answers) => new()
    {
        SiteId = siteId ?? SiteId, DoneDate = doneDate ?? D(2, 11), Answers = answers.ToList()
    };

    private static OfficeRegistrationAnswerModel Answer(int fieldId, string? value, string? deviation = null) => new()
    {
        FieldId = fieldId, Value = value, Deviation = deviation != null, DeviationNote = deviation
    };

    /// <summary>Everything a registration writes, for one round.</summary>
    private async Task<string> WrittenAsync(int complianceId, int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var compliance = await db.Compliances.AsNoTracking().Where(x => x.Id == complianceId)
            .Select(x => new { x.WorkflowState, x.Version }).SingleAsync();
        var registrations = await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == caseId);
        var hits = await db.ControlRuleHits.CountAsync(x => x.ComplianceId == complianceId);
        var tasks = await FollowUpsOfAsync(db, complianceId);
        var sdkCase = caseId <= 0
            ? null
            : await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.Id == caseId)
                .Select(x => new { x.Status, x.Version, x.SiteId }).SingleAsync();
        return $"{compliance} registrations={registrations} hits={hits} tasks={tasks} case={sdkCase}";
    }

    /// <summary>The fixture's database is seeded once: rows of other tests' rounds are counted out by the round.</summary>
    private static Task<int> FollowUpsOfAsync(BackendConfigurationPnDbContext db, int complianceId) =>
        db.AdhocTasks.CountAsync(x => x.SourceRef != null && x.SourceRef.StartsWith($"ctl:{complianceId}:"));

    private async Task<string> LocalizedAsync(string key) =>
        await RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x.GetString(key)));

    // ------------------------------------------------------------------ registering

    [Test]
    public async Task Register_WorkerAndDateOnCase_RegistrarOnlyInNewTable_ExistingIndexShowsWorkerNotRegistrar()
    {
        var control = await ControlAsync();
        var worker = await SeedSiteAsync("Bo Brugsen", PropertyId);
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);

        var body = Body(worker, D(2, 11), Answer(fields["Aflæst"], "2,5"), Answer(fields["Bemærkning"], "Ok"));
        body.Note = "  Ringet ind  ";
        var result = await RegisterAsync(round.ComplianceId, body);

        Assert.That((result.CaseId, result.AlreadyRegistered), Is.EqualTo((round.CaseId, false)));
        Assert.That(result.FollowUpTaskIds, Is.Empty);
        Assert.That(result.Warnings, Is.Empty);

        var sdkCase = await MicrotingDbContext!.Cases.AsNoTracking().SingleAsync(x => x.Id == round.CaseId);
        Assert.That((sdkCase.Status, sdkCase.SiteId), Is.EqualTo((100, (int?)worker)), "the worker is on the case");
        Assert.That(sdkCase.DoneAtUserModifiable, Is.EqualTo(D(2, 11)));
        var values = await MicrotingDbContext.FieldValues.AsNoTracking().Where(x => x.CaseId == round.CaseId)
            .ToDictionaryAsync(x => x.FieldId!.Value, x => x.Value);
        Assert.That(values[fields["Aflæst"]], Is.EqualTo("2.5"), "stored as the app stores a number");
        Assert.That(values[fields["Bemærkning"]], Is.EqualTo("Ok"));

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.Compliances.Where(x => x.Id == round.ComplianceId).Select(x => x.WorkflowState)
            .SingleAsync(), Is.EqualTo(Constants.WorkflowStates.Removed));
        var registration = await db.ControlOfficeRegistrations.AsNoTracking()
            .SingleAsync(x => x.MicrotingSdkCaseId == round.CaseId);
        Assert.That((registration.MicrotingSdkCaseId, registration.RegisteredByUserId, registration.RegisteredByName,
                registration.Note, registration.RegisteredAt),
            Is.EqualTo((round.CaseId, 1, Registrar, "Ringet ind", Today.AddHours(10))));
        Assert.That(await db.ControlRuleHits.CountAsync(x => x.ComplianceId == round.ComplianceId), Is.Zero,
            "no deviation, no hit");

        var index = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
        {
            ((BackendConfigurationComplianceReportService)x).UtcNow = () => Today.AddHours(10);
            return x.Index(new ComplianceReportRequestModel
            {
                PropertyId = PropertyId, Status = "all", DateFrom = D(1, 1), DateTo = D(2, 28), PageSize = 0,
                Sort = "TaskDate", IsSortDsc = false
            });
        });
        Assert.That(index.Success, Is.True, index.Message);
        var row = index.Model.Entities.Single(x => x.ComplianceId == round.ComplianceId);
        Assert.That(row.Completed, Is.True);
        Assert.That(row.WorkerNames, Is.EqualTo(new[] { "Bo Brugsen" }), "the worker, not the registrar");
    }

    [Test]
    public async Task Register_Deviation_OneFollowUpAssignedDueIn7Days()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var form = (await OfficeAsync(x => x.GetAsync(round.ComplianceId, CancellationToken.None))).Model;

        var result = await RegisterAsync(round.ComplianceId,
            Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: " Måleren er utæt ")));

        Assert.That(result.FollowUpTaskIds, Has.Count.EqualTo(1));
        Assert.That(result.Warnings, Is.Empty);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = await db.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == result.FollowUpTaskIds[0]);
        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.New), "assigned at once: New, not Til fordeling");
        Assert.That(task.DeadlineDate, Is.EqualTo(new DateOnly(2025, 2, 18)), "done date + 7 days");
        Assert.That(task.CreatedByName, Is.EqualTo("Compliance (ny)"));
        Assert.That(task.Title, Is.EqualTo($"{form.ControlName} – Aflæst"));
        Assert.That(task.Description, Is.EqualTo("Måleren er utæt · Testgården"));
        Assert.That(task.SourceRef, Is.EqualTo($"ctl:{round.ComplianceId}:{fields["Aflæst"]}:0"));
        Assert.That(task.PropertyId, Is.EqualTo(PropertyId));
        Assert.That(await db.AdhocTaskAssignments.Where(x => x.AdhocTaskId == task.Id).Select(x => x.WorkerId)
            .ToListAsync(), Is.EqualTo(new[] { SiteId }));

        var hit = await db.ControlRuleHits.AsNoTracking().SingleAsync(x => x.ComplianceId == round.ComplianceId);
        Assert.That((hit.ControlTaskLinkId, hit.ComplianceId, hit.MicrotingSdkCaseId, hit.FieldId, hit.FieldRuleId),
            Is.EqualTo((control.LinkId, round.ComplianceId, round.CaseId, fields["Aflæst"], 0)));
        Assert.That((hit.Action, hit.Source, hit.Text, hit.AdhocTaskId),
            Is.EqualTo((FieldRuleAction.CreateFollowUp, ControlHitSource.Office, "Måleren er utæt", (int?)task.Id)));
    }

    [Test]
    public async Task Register_Repeat_MakesNothingNew()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var body = Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt"));
        var first = await RegisterAsync(round.ComplianceId, body);
        var written = await WrittenAsync(round.ComplianceId, round.CaseId);
        var calls = FollowUpCalls;

        var repeat = await RegisterAsync(round.ComplianceId, body);

        Assert.That(repeat.AlreadyRegistered, Is.True);
        Assert.That(repeat.FollowUpTaskIds, Is.EqualTo(first.FollowUpTaskIds));
        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(written));
        Assert.That(FollowUpCalls, Is.EqualTo(calls), "no follow-up was asked for again");
    }

    /// <summary>F2: a repeat is recognised by its registration before the "already done" refusal can answer.</summary>
    [Test]
    public async Task Register_RepeatAfterSuccess_Answers200AlreadyRegistered()
    {
        var control = await ControlAsync();
        var other = await SeedSiteAsync("Bo Brugsen", PropertyId);
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        await RegisterAsync(round.ComplianceId, Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3")));
        var written = await WrittenAsync(round.ComplianceId, round.CaseId);

        var repeat = await RegisterAsync(round.ComplianceId,
            Body(other, D(2, 12), Answer(fields["Aflæst"], "4", deviation: "Ny afvigelse")));

        Assert.That((repeat.AlreadyRegistered, repeat.CaseId), Is.EqualTo((true, round.CaseId)));
        Assert.That(repeat.FollowUpTaskIds, Is.Empty);
        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(written),
            "a repeat writes nothing else, whatever it says");
    }

    [Test]
    public async Task Register_FollowUpFails_RegistrationKept_RepeatFinishesIt()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var body = Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt"));
        FollowUpsFail = true;

        var failed = await RegisterAsync(round.ComplianceId, body);

        Assert.That(failed.AlreadyRegistered, Is.False);
        Assert.That(failed.FollowUpTaskIds, Is.Empty);
        Assert.That(failed.Warnings, Is.EqualTo(new[] { await LocalizedAsync(Errors.FollowUpFailed) }));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
                Is.EqualTo(1), "the registration is kept");
            var hit = await db.ControlRuleHits.AsNoTracking().SingleAsync(x => x.ComplianceId == round.ComplianceId);
            Assert.That(hit.AdhocTaskId, Is.Null);
            Assert.That(await FollowUpsOfAsync(db, round.ComplianceId), Is.Zero);
        }

        Assert.That(await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.Id == round.CaseId)
            .Select(x => x.Status).SingleAsync(), Is.EqualTo(100), "the round is done");

        FollowUpsFail = false;
        var repeat = await RegisterAsync(round.ComplianceId, body);

        Assert.That(repeat.AlreadyRegistered, Is.True);
        Assert.That(repeat.FollowUpTaskIds, Has.Count.EqualTo(1));
        Assert.That(repeat.Warnings, Is.Empty);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
                Is.EqualTo(1));
            var hit = await db.ControlRuleHits.AsNoTracking().SingleAsync(x => x.ComplianceId == round.ComplianceId);
            Assert.That(hit.AdhocTaskId, Is.EqualTo(repeat.FollowUpTaskIds[0]));
            Assert.That(await FollowUpsOfAsync(db, round.ComplianceId), Is.EqualTo(1),
                "exactly that follow-up and nothing else");
        }

        var calls = FollowUpCalls;
        var third = await RegisterAsync(round.ComplianceId, body);
        Assert.That(third.FollowUpTaskIds, Is.EqualTo(repeat.FollowUpTaskIds));
        Assert.That(FollowUpCalls, Is.EqualTo(calls));
    }

    /// <summary>
    /// Review Focus 2: "Registrer" clicked twice. Both POSTs pass every check before either replies (the seam holds
    /// them); one registers, the other answers 409 "Runden er allerede udført", never 500.
    /// </summary>
    [Test]
    public async Task Register_TwoConcurrent_OneRegistrationOneFollowUp()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var arrived = 0;
        var bothChecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task Hold()
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                bothChecked.SetResult();
            }

            await bothChecked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }

        async Task<(int Status, OfficeRegistrationResultModel? Model, IReadOnlyList<string> Keys)> Post()
        {
            try
            {
                var answer = await OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
                    Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt")),
                    CancellationToken.None), Hold);
                Assert.That(answer.Success, Is.True, answer.Message);
                return (200, answer.Model, []);
            }
            catch (ComplianceRequestException e)
            {
                return (e.StatusCode, null, e.ErrorKeys);
            }
        }

        var outcomes = await Task.WhenAll(Task.Run(Post), Task.Run(Post));

        Assert.That(outcomes.Select(x => x.Status).Order(), Is.EqualTo(new[] { 200, 409 }));
        var refused = outcomes.Single(x => x.Status == 409);
        Assert.That(refused.Keys, Is.EqualTo(new[] { Errors.AlreadyDone }));
        var registered = outcomes.Single(x => x.Status == 200).Model!;
        Assert.That(registered.FollowUpTaskIds, Has.Count.EqualTo(1));

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
            Is.EqualTo(1));
        Assert.That(await db.ControlRuleHits.CountAsync(x => x.ComplianceId == round.ComplianceId), Is.EqualTo(1));
        Assert.That(await FollowUpsOfAsync(db, round.ComplianceId), Is.EqualTo(1));
        Assert.That(FollowUpCalls, Is.EqualTo(1));
    }

    /// <summary>
    /// I1: the reply succeeded but the registrar and the deviations cannot be stored, twice. The round stays done and
    /// the office is told (200 with a warning), never a clean success.
    /// </summary>
    [Test]
    public async Task Register_RecordFailsTwice_RoundDone_Answers200WithWarning()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var attempts = 0;

        // Body takes no registration note; it is set on the model.
        var body = Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: SecretDeviationNote));
        body.Note = RegistrationNote;
        var answer = await OfficeAsync(x => x.RegisterAsync(round.ComplianceId, body, CancellationToken.None),
            configure: service => service.BeforeRecord = () =>
            {
                attempts++;
                throw new InvalidOperationException("the record fails (test)");
            });

        Assert.That(answer.Success, Is.True, answer.Message);
        Assert.That(attempts, Is.EqualTo(2), "tried once more before giving up");
        Assert.That((answer.Model.CaseId, answer.Model.AlreadyRegistered), Is.EqualTo((round.CaseId, false)));
        Assert.That(answer.Model.FollowUpTaskIds, Is.Empty);
        Assert.That(answer.Model.Warnings, Is.EqualTo(new[] { await LocalizedAsync(Errors.RecordFailed) }));
        Assert.That(await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.Id == round.CaseId)
            .Select(x => x.Status).SingleAsync(), Is.EqualTo(100), "the round is done");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId), Is.Zero);
        Assert.That(await db.ControlRuleHits.CountAsync(x => x.ComplianceId == round.ComplianceId), Is.Zero);
        Assert.That(FollowUpCalls, Is.Zero);

        // Observability carries identifiers only: no note, no name, no answer value.
        var fieldId = fields["Aflæst"];
        var logged = string.Join("\n", OfficeLog.Entries);
        Assert.That(logged, Does.Match($@"\bcase {round.CaseId}\b"));
        Assert.That(logged, Does.Match($@"deviation field ids: {fieldId}\b"), "the field id as its own token");
        Assert.That(logged, Does.Not.Contain(SecretDeviationNote).And.Not.Contain(RegistrationNote)
            .And.Not.Contain(PersonInNotes).And.Not.Contain(Registrar));
        var facts = ComplianceOfficeRegistrationService.RecordFailedFacts(
            new Compliance { Id = round.ComplianceId, MicrotingSdkCaseId = round.CaseId }, 1,
            [new OfficeDeviation(fieldId, SecretDeviationNote)]);
        Assert.That(facts.Keys, Is.EquivalentTo(new[] { "caseId", "complianceId", "registeredByUserId", "deviationFieldIds" }));
        Assert.That(facts.Values.Select(x => x.ToString()), Has.None.Contains(PersonInNotes));
        Assert.That(facts["deviationFieldIds"], Is.EqualTo(fieldId.ToString()));
    }

    [Test]
    public async Task Register_RecordFailsOnce_RetryStoresItAndMakesTheFollowUp()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var attempts = 0;

        var answer = await OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
                Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt")), CancellationToken.None),
            configure: service => service.BeforeRecord = () =>
                ++attempts == 1 ? throw new InvalidOperationException("the record fails once (test)") : Task.CompletedTask);

        Assert.That(answer.Success, Is.True, answer.Message);
        Assert.That(attempts, Is.EqualTo(2));
        Assert.That(answer.Model.Warnings, Is.Empty);
        Assert.That(answer.Model.FollowUpTaskIds, Has.Count.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
            Is.EqualTo(1));
        Assert.That(await db.ControlRuleHits.CountAsync(x => x.ComplianceId == round.ComplianceId), Is.EqualTo(1),
            "the failed attempt left nothing behind");
    }

    /// <summary>
    /// N3: the first attempt's commit landed but its answer was lost. The second attempt finds the registration and
    /// counts it as stored: no warning, one registration, one follow-up.
    /// </summary>
    [Test]
    public async Task Register_RecordCommittedButAnswerLost_NoWarning()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var lost = 0;

        var answer = await OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
                Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt")), CancellationToken.None),
            configure: service => service.AfterRecord = () =>
                ++lost == 1 ? throw new InvalidOperationException("the commit's answer is lost (test)") : Task.CompletedTask);

        Assert.That(answer.Success, Is.True, answer.Message);
        Assert.That(lost, Is.EqualTo(1), "the second attempt wrote nothing");
        Assert.That(answer.Model.Warnings, Is.Empty);
        Assert.That(answer.Model.FollowUpTaskIds, Has.Count.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlOfficeRegistrations.CountAsync(x => x.MicrotingSdkCaseId == round.CaseId),
            Is.EqualTo(1));
        Assert.That(await db.ControlRuleHits.CountAsync(x => x.ComplianceId == round.ComplianceId), Is.EqualTo(1));
    }

    /// <summary>N1: the registrar is read before the reply, so a failing lookup leaves the round untouched.</summary>
    [Test]
    public async Task Register_RegistrarLookupFails_RoundNotDone()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var before = await WrittenAsync(round.ComplianceId, round.CaseId);
        await RequestAsync((IUserService user) =>
        {
            user.GetCurrentUserFullName().Returns<Task<string>>(_ => throw new InvalidOperationException("lookup (test)"));
            return Task.FromResult(0);
        });

        await Assert.ThatAsync(() => OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
            Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt")), CancellationToken.None)),
            Throws.InvalidOperationException);

        Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(before),
            "nothing replied, nothing written");
    }

    /// <summary>I2: another registration of the round holds its (tenant-scoped) lock: 409 "try again", nothing written.</summary>
    [Test]
    public async Task Register_RoundLocked_Answers409Busy_NothingWritten()
    {
        var control = await ControlAsync();
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        var before = await WrittenAsync(round.ComplianceId, round.CaseId);

        await using var holder = CreateFreshBackendConfigurationDbContext();
        await holder.Database.OpenConnectionAsync();
        var lockName = ComplianceNamedLocks.OfficeLockNameFor(
            await ComplianceNamedLocks.DatabaseNameAsync(holder, CancellationToken.None), round.CaseId);
        Assert.That((await holder.Database.SqlQueryRaw<int?>("SELECT GET_LOCK({0}, 0) AS `Value`", lockName)
            .ToListAsync()).Single(), Is.EqualTo(1));
        try
        {
            var (code, keys) = await RefusalAsync(() => OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
                    Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3")), CancellationToken.None),
                configure: service => service.LockTimeoutSeconds = 1));

            Assert.That((code, keys.Single()), Is.EqualTo((409, Errors.Busy)));
            Assert.That(await WrittenAsync(round.ComplianceId, round.CaseId), Is.EqualTo(before));
        }
        finally
        {
            await holder.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", lockName);
            await holder.Database.CloseConnectionAsync();
        }
    }

    [TestCase("not a control", 404, Errors.RoundNotFound)]
    [TestCase("already done", 409, Errors.AlreadyDone)]
    [TestCase("not deployed", 409, Errors.NotDeployed)]
    [TestCase("deadline after today", 400, Errors.FutureTask)]
    [TestCase("done date after today", 400, Errors.DoneDateInFuture)]
    [TestCase("done date with a time", 400, Errors.DoneDateInvalid)]
    [TestCase("worker not on property", 400, Errors.WorkerNotOnProperty)]
    [TestCase("validator error", 400, null)]
    public async Task Register_Refused_NothingWritten(string refusal, int status, string? key)
    {
        var control = await ControlAsync();
        var deadline = refusal == "deadline after today" ? D(2, 13) : D(2, 10);
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, deadline, done: refusal == "already done");
        var fields = await FieldIdsAsync(round.CaseId);
        var complianceId = round.ComplianceId;
        var caseId = round.CaseId;
        var body = Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3", deviation: "Utæt"));
        switch (refusal)
        {
            case "not a control":
            case "not deployed":
            {
                await using var db = CreateFreshBackendConfigurationDbContext();
                var row = new Compliance
                {
                    PlanningId = refusal == "not a control" ? 999_999 : control.PlanningId, PropertyId = PropertyId,
                    Deadline = D(2, 9), StartDate = D(2, 9), MicrotingSdkCaseId = refusal == "not a control" ? caseId : 0,
                    ItemName = "Runde", AreaName = "Område", CreatedByUserId = 1, UpdatedByUserId = 1
                };
                await row.Create(db);
                complianceId = row.Id;
                break;
            }
            case "done date after today":
                body.DoneDate = D(2, 13);
                break;
            case "done date with a time":
                body.DoneDate = D(2, 11).AddHours(10);
                break;
            case "worker not on property":
                body.SiteId = await SeedSiteAsync("Fremmed", await SeedPropertyAsync("Nabogården"));
                break;
            case "validator error":
                body.Answers = [Answer(fields["Bemærkning"], "Ok")];
                break;
        }

        var before = await WrittenAsync(complianceId, refusal == "not deployed" ? 0 : caseId);
        var (code, keys) = await RefusalAsync(() =>
            OfficeAsync(x => x.RegisterAsync(complianceId, body, CancellationToken.None)));

        Assert.That(code, Is.EqualTo(status), string.Join(", ", keys));
        if (key != null)
        {
            Assert.That(keys, Is.EqualTo(new[] { key }));
        }
        else
        {
            Assert.That(keys, Is.EqualTo(new[] { $"Aflæst: {await LocalizedAsync(Errors.FieldRequired)}" }));
        }

        Assert.That(await WrittenAsync(complianceId, refusal == "not deployed" ? 0 : caseId), Is.EqualTo(before),
            "nothing was written");
    }

    [Test]
    public async Task Register_ModuleOff_Answers404()
    {
        await SwitchOffAsync();
        var (code, keys) = await RefusalAsync(() =>
            OfficeAsync(x => x.RegisterAsync(1, Body(), CancellationToken.None)));
        Assert.That((code, keys.Single()), Is.EqualTo((404, Services.ComplianceRollouts.ComplianceRolloutErrors.ModuleOff)));
    }

    // ------------------------------------------------------------------ the dialog

    [Test]
    public async Task Get_DefaultWorker_MostFrequent_FieldsWithoutLeftOut()
    {
        var control = await ControlAsync();
        var bo = await SeedSiteAsync("Bo Brugsen", PropertyId);
        var gone = await SeedSiteAsync("Gitte Gået", PropertyId);
        await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 6), done: true, siteId: SiteId);
        await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 13), done: true, siteId: bo);
        await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 20), done: true, siteId: bo);
        foreach (var day in new[] { 27, 28, 29 })
        {
            await SeedRoundAsync(control.PlanningId, PropertyId, D(1, day), done: true, siteId: gone);
        }

        // Gitte did it most often but no longer works on the property.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var link = await db.PropertyWorkers.SingleAsync(x => x.PropertyId == PropertyId && x.WorkerId == gone);
            await link.Delete(db);
        }

        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var fields = await FieldIdsAsync(round.CaseId);
        await (await SdkAsync()).CaseExcludeFields(round.CaseId, [fields["Bemærkning"]]);

        var answer = await OfficeAsync(x => x.GetAsync(round.ComplianceId, CancellationToken.None));

        Assert.That(answer.Success, Is.True, answer.Message);
        var form = answer.Model;
        Assert.That((form.ComplianceId, form.PropertyId, form.PropertyName, form.PlannedDate, form.AlreadyRegistered),
            Is.EqualTo((round.ComplianceId, PropertyId, "Testgården", D(2, 10), false)));
        Assert.That(form.ControlName, Is.Not.Empty);
        Assert.That(form.DefaultWorkerSiteId, Is.EqualTo(bo), "the most frequent current worker");
        Assert.That(form.Workers.Select(x => x.SiteId), Is.EquivalentTo(new[] { SiteId, bo }));
        Assert.That(form.Fields.Select(x => x.Label), Is.EqualTo(new[] { "Aflæst", "Foto" }),
            "the left-out field is not offered");
        var number = form.Fields[0];
        Assert.That((number.FieldId, number.FieldType, number.Required, number.OfficeCanFill, number.Unit,
                number.MinValue, number.MaxValue, number.Decimals),
            Is.EqualTo((fields["Aflæst"], FieldTypes.Number, true, true, "m³", "0", "10", (int?)1)));
        var picture = form.Fields[1];
        Assert.That((picture.FieldType, picture.Required, picture.OfficeCanFill),
            Is.EqualTo((FieldTypes.Picture, false, false)), "a photo is taken in the app");

        // A left-out field takes no value either.
        var (code, _) = await RefusalAsync(() => OfficeAsync(x => x.RegisterAsync(round.ComplianceId,
            Body(SiteId, D(2, 11), Answer(fields["Aflæst"], "3"), Answer(fields["Bemærkning"], "x")),
            CancellationToken.None)));
        Assert.That(code, Is.EqualTo(400));
    }

    /// <summary>
    /// "All generations": rounds done under a closed generation of the control (its link removed) count too. Gitte did
    /// two under the old generation, Bo one under the current one.
    /// </summary>
    [Test]
    public async Task Get_DefaultWorker_CountsRemovedGenerations()
    {
        var control = await ControlAsync();
        var bo = await SeedSiteAsync("Bo Brugsen", PropertyId);
        var gitte = await SeedSiteAsync("Gitte Gammel", PropertyId);
        var boRound = await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 6), done: true, siteId: bo);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var current = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == control.LinkId);
            var oldPlanningId = 900_000 + control.LinkId;
            var old = current;
            old.Id = 0;
            old.Generation = current.Generation - 1;
            old.ItemPlanningId = oldPlanningId;
            old.AreaRulePlanningId = 0;
            await old.Create(db);
            await old.Delete(db);

            await using var ip = CreateFreshItemsPlanningDbContext();
            var template = await ip.PlanningCaseSites.AsNoTracking()
                .SingleAsync(x => x.MicrotingSdkCaseId == boRound.CaseId);
            foreach (var _ in new[] { 1, 2 })
            {
                await new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningCaseSite
                {
                    PlanningId = oldPlanningId, PlanningCaseId = template.PlanningCaseId, Status = 100,
                    DoneByUserId = gitte, DoneByUserName = "Gitte Gammel", MicrotingSdkSiteId = gitte,
                    MicrotingSdkeFormId = template.MicrotingSdkeFormId, CreatedByUserId = 1, UpdatedByUserId = 1
                }.Create(ip);
            }
        }

        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));
        var form = (await OfficeAsync(x => x.GetAsync(round.ComplianceId, CancellationToken.None))).Model;

        Assert.That(form.DefaultWorkerSiteId, Is.EqualTo(gitte));
    }

    [Test]
    public async Task Get_Tie_LowestSiteId()
    {
        var control = await ControlAsync();
        var bo = await SeedSiteAsync("Bo Brugsen", PropertyId);
        await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 6), done: true, siteId: bo);
        await SeedRoundAsync(control.PlanningId, PropertyId, D(1, 13), done: true, siteId: SiteId);
        var round = await SeedRoundAsync(control.PlanningId, PropertyId, D(2, 10));

        var form = (await OfficeAsync(x => x.GetAsync(round.ComplianceId, CancellationToken.None))).Model;

        Assert.That(form.DefaultWorkerSiteId, Is.EqualTo(Math.Min(SiteId, bo)));
    }
}
