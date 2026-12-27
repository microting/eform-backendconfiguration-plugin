#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.SdkCases;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Google.Protobuf;
using global::Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;
using FieldFrequencyUnit = Microting.eForm.Infrastructure.Constants.FieldFrequencyUnit;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// C1 (rules 4c), module on: a Number's limit operators fire on a completion, a follow-up rule's own task text titles
/// its follow-up, a rule saved with <c>c=1</c> carries the round's photos (Picture fields and free photos) and
/// comment, a rule without it makes today's follow-up, and the free photos of "Tilføj kommentar eller billede".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpC1Tests : ControlFollowUpTestBase
{
    private const string PropertyName = "Grænsegården";

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly List<AsyncServiceScope> _scopes = [];

    [TearDown]
    public async Task DisposeScopes()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        _scopes.Clear();
    }

    // ------------------------------------------------------------------ helpers

    private async Task<IServiceProvider> ScopeAsync()
    {
        var scope = await RequestAsync((IServiceScopeFactory x) => Task.FromResult(x.CreateAsyncScope()));
        _scopes.Add(scope);
        return scope.ServiceProvider;
    }

    /// <summary>The rule run with its consequences; a stored photo reads as <see cref="Png"/>.</summary>
    private async Task<ControlRuleRunner> RunnerAsync(FakeAdhocPhotoStorage photos)
    {
        var sp = await ScopeAsync();
        var db = sp.GetRequiredService<BackendConfigurationPnDbContext>();
        var core = sp.GetRequiredService<IEFormCoreService>();
        var adhoc = AdhocTestKit.CreateSut(db, core, photos, sp.GetRequiredService<IWorkerTagMembershipService>());
        var consequences = new ControlRuleConsequences(db, core, adhoc,
            sp.GetRequiredService<IWorkerTagMembershipService>(),
            sp.GetRequiredService<ILogger<ControlRuleConsequences>>())
        {
            GetFileFromStorageAsync = (_, _) => Task.FromResult<Stream>(new MemoryStream(Png))
        };
        return new ControlRuleRunner(db, core, sp.GetRequiredService<IControlFormFields>(),
            sp.GetRequiredService<ILogger<ControlRuleRunner>>(), consequences);
    }

    /// <summary>
    /// The app's Events service as <see cref="ControlFollowUpTestBase.EventsSutAsync"/> builds it, for a request whose
    /// <c>x-client-capabilities</c> header is <paramref name="capabilities"/> (null: no header, an old app).
    /// </summary>
    private async Task<EventsGrpcService> EventsSutForAppAsync(string? capabilities)
    {
        var sp = await ScopeAsync();
        var settings = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        settings.Value.Returns(new BackendConfigurationBaseSettings());
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var languageId = await sdk.Sites.Where(x => x.Id == SiteId).Select(x => x.LanguageId).SingleAsync();
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(Task.FromResult(SiteId));
        resolver.GetSiteLanguageIdAsync(Arg.Any<int?>()).Returns(Task.FromResult<int?>(languageId));
        var http = new DefaultHttpContext();
        if (capabilities != null)
        {
            http.Request.Headers[ClientRules.Header] = capabilities;
        }

        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        var db = sp.GetRequiredService<BackendConfigurationPnDbContext>();
        return new EventsGrpcService(
            sp.GetRequiredService<IBackendConfigurationCalendarService>(),
            new BackendConfigurationPropertiesService(sp.GetRequiredService<IEFormCoreService>(),
                sp.GetRequiredService<Microting.eFormApi.BasePn.Abstractions.IUserService>(), db,
                sp.GetRequiredService<IBackendConfigurationLocalizationService>(),
                sp.GetRequiredService<ItemsPlanningPnDbContext>(), settings,
                sp.GetRequiredService<ILogger<BackendConfigurationPropertiesService>>(),
                Substitute.For<ITailBiteSetupService>()),
            new BackendConfigurationUserPropertyAccess(db),
            resolver,
            sp.GetRequiredService<IEFormCoreService>(),
            db,
            sp.GetRequiredService<ItemsPlanningPnDbContext>(),
            sp.GetRequiredService<IEventDeployService>(),
            sp.GetRequiredService<ILogger<EventsGrpcService>>(),
            appSettings: settings,
            roundFieldsService: sp.GetRequiredService<IRoundFieldsService>(),
            controlFormFields: sp.GetRequiredService<IControlFormFields>(),
            controlRuleRunner: sp.GetRequiredService<IControlRuleRunner>(),
            httpContextAccessor: accessor);
    }

    private async Task<IReadOnlyList<FormField>> EventFieldsForAppAsync(string? capabilities, DateTime day,
        SeededRound round)
    {
        var got = await (await EventsSutForAppAsync(capabilities)).GetEvent(new GetEventRequest
        {
            Key = new EventKey
            {
                EventId = InvariantDigits(round.TaskId), PlanDayKey = DayKeyOf(day), ComplianceId = round.ComplianceId
            }
        }, new AdhocCallContext());
        Assert.That(got.Found, Is.True);
        return got.Event.Fields;
    }

    /// <summary>A Number "Temperatur" °C with <paramref name="rules"/>, a Picture "Foto" and a weekly text.</summary>
    private static TemplateFieldSeed[] Shapes(params ComplianceFieldRuleModel[] rules) =>
    [
        new(FieldTypes.Number, "Temperatur", Unit: "°C", Rules: rules),
        new(FieldTypes.Picture, "Foto"),
        new(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1)
    ];

    private static ComplianceFieldRuleModel Limit(FieldRuleCondition condition, string limit, FieldRuleAction action,
        string? actionValue = null) => new()
    {
        Condition = condition, ConditionValue = limit, Action = action, ActionValue = actionValue
    };

    /// <summary>A running control of <paramref name="shapes"/> and one of its rounds in the past, module on.</summary>
    private async Task<(DateTime Day, SeededRound Round)> ControlRoundAsync(params TemplateFieldSeed[] shapes)
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var (open, openRound) = await SeedControlRoundAsync(propertyId, "Hold Grænse", shapes);
        await SwitchOnAsync();
        var past = open;
        while (past >= DateTime.UtcNow.Date.AddDays(-7))
        {
            past = past.AddDays(-7);
        }

        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.AreaRulePlanningId == openRound.TaskId);
        var (complianceId, caseId) = await SeedRoundAsync(link.ItemPlanningId, propertyId, past);
        return (past, openRound with { ComplianceId = complianceId, CaseId = caseId });
    }

    private static CompleteEventRequest Completion(DateTime day, SeededRound round, string comment, string number) =>
        new()
        {
            EventId = InvariantDigits(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = comment, DoneAtUserModifiable = DayKeyOf(day), RulesAware = true,
            FieldValues = { new FieldValueWrite { FieldId = round.FieldIds[0], Value = number } }
        };

    private async Task CompleteAsync(IControlRuleRunner runner, CompleteEventRequest request)
    {
        var response = await (await EventsSutAsync(SiteId, controlRuleRunner: runner)).CompleteEvent(request,
            new AdhocCallContext());
        Assert.That(response.Event.Completed, Is.True, "the completion is never refused");
    }

    /// <summary>A free photo ("Tilføj kommentar eller billede") of the round into <paramref name="slot"/>.</summary>
    private async Task<UploadPhotoResponse> UploadFreePhotoAsync(SeededRound round, int slot, int fieldId = 0) =>
        await (await EventsSutAsync(SiteId)).UploadPhoto(new Chunks(
        [
            new UploadPhotoChunk
            {
                Meta = new UploadPhotoMeta
                {
                    EventId = InvariantDigits(round.TaskId), Slot = slot, ContentType = "image/png",
                    ClientTsUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ComplianceId = round.ComplianceId,
                    MicrotingSdkCaseId = round.CaseId, FieldId = fieldId, Free = true
                }
            },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom(Png) }
        ]), new AdhocCallContext());

    private async Task<List<ControlRuleHit>> HitsOfAsync(int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking().Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId > 0)
            .OrderBy(x => x.FieldRuleId).ToListAsync();
    }

    private async Task<(AdhocTaskEntity Task, int Photos)> FollowUpAsync(int complianceId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = await db.AdhocTasks.AsNoTracking()
            .SingleAsync(x => x.SourceRef != null && x.SourceRef.StartsWith($"ctl:{complianceId}:"));
        return (task, await db.AdhocTaskPhotos.CountAsync(x => x.AdhocTaskId == task.Id));
    }

    private sealed class Chunks(IEnumerable<UploadPhotoChunk> items) : IAsyncStreamReader<UploadPhotoChunk>
    {
        private readonly Queue<UploadPhotoChunk> _items = new(items);
        public UploadPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }

    // ------------------------------------------------------------------ templates

    [Test]
    public async Task ControlFollowUpC1_LimitRule_Saved_LimitStoredAsPointNumber()
    {
        var (_, fieldIds) = await SeedControlTemplateAsync(Shapes(
            Limit(FieldRuleCondition.GreaterOrEqual, "25,5", FieldRuleAction.RequirePhoto)));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rule = await db.FieldRules.AsNoTracking().SingleAsync(x => x.FieldId == fieldIds[0]);
        Assert.That((rule.Condition, rule.ConditionValue), Is.EqualTo((FieldRuleCondition.GreaterOrEqual, "25.5")));
    }

    // ------------------------------------------------------------------ rules and follow-ups

    [Test]
    public async Task ControlFollowUpC1_SeveralLimits_EachFiresOnItsOwn()
    {
        var (day, round) = await ControlRoundAsync(Shapes(
            Limit(FieldRuleCondition.LessThan, "5", FieldRuleAction.RequireComment),
            Limit(FieldRuleCondition.GreaterThan, "25", FieldRuleAction.RequirePhoto),
            Limit(FieldRuleCondition.GreaterThan, "25", FieldRuleAction.RequireComment)));

        await CompleteAsync(await RunnerAsync(new FakeAdhocPhotoStorage()), Completion(day, round, "Varmt", "30"));

        var hits = await HitsOfAsync(round.CaseId);
        Assert.That(hits.Select(x => (x.Action, x.EvidenceMissing)), Is.EqualTo(new[]
        {
            (FieldRuleAction.RequirePhoto, true), (FieldRuleAction.RequireComment, false)
        }), "only the limits above 25 fire; the photo is missing, the comment is there");
    }

    [Test]
    public async Task ControlFollowUpC1_FollowUpWithOwnTextAndEvidence_CarriesPhotosAndComment()
    {
        var (day, round) = await ControlRoundAsync(Shapes(
            Limit(FieldRuleCondition.GreaterThan, "25", FieldRuleAction.CreateFollowUp,
                "3;c=1;t=For høj temperatur i foderkøkken")));
        var photos = new FakeAdhocPhotoStorage();
        await UploadPhotoAsync(round, round.FieldIds[1], slot: 0);
        await UploadFreePhotoAsync(round, slot: 1);

        await CompleteAsync(await RunnerAsync(photos), Completion(day, round, "Ventil 3 utæt", "30"));

        var (task, photoCount) = await FollowUpAsync(round.ComplianceId);
        Assert.That(task.Title, Is.EqualTo("For høj temperatur i foderkøkken"));
        Assert.That(task.Description, Does.StartWith("Temperatur: 30 °C · " + PropertyName));
        Assert.That(task.Description, Does.EndWith("\nKommentar: Ventil 3 utæt"));
        Assert.That(photoCount, Is.EqualTo(2), "the Picture field's photo and the free photo");
        Assert.That(photos.PutCount, Is.EqualTo(2));
    }

    [Test]
    public async Task ControlFollowUpC1_FollowUpWithoutEvidenceFlag_TodaysFollowUp()
    {
        var (day, round) = await ControlRoundAsync(Shapes(
            Limit(FieldRuleCondition.GreaterThan, "25", FieldRuleAction.CreateFollowUp, "3")));
        await UploadPhotoAsync(round, round.FieldIds[1], slot: 0);

        await CompleteAsync(await RunnerAsync(new FakeAdhocPhotoStorage()), Completion(day, round, "Ventil 3 utæt", "30"));

        var (task, photoCount) = await FollowUpAsync(round.ComplianceId);
        Assert.That(task.Title, Does.EndWith(" – Temperatur"), "today's title: <kontrol> – <felt>");
        Assert.That(task.Description, Does.Not.Contain("Kommentar"));
        Assert.That(photoCount, Is.Zero, "a rule without c=1 copies no photo, as before C1");
    }

    // ------------------------------------------------------------------ handshake

    [Test]
    public async Task ControlFollowUpC1_GetServerInfo_OnlyAnAnnouncingAppSeesFieldRules2_Last()
    {
        await SwitchOnAsync();

        var old = await (await EventsSutForAppAsync(null)).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());
        var other = await (await EventsSutForAppAsync("something_else")).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());
        var announcing = await (await EventsSutForAppAsync("field_rules_2")).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());

        Assert.That(old.Capabilities, Does.Contain("field_rules").And.Not.Contain(ClientRules.FieldRules2));
        Assert.That(other.Capabilities, Is.EqualTo(old.Capabilities));
        Assert.That(announcing.Capabilities, Is.EqualTo(old.Capabilities.Append(ClientRules.FieldRules2)));
    }

    [Test]
    public async Task ControlFollowUpC1_GetServerInfo_SwitchOff_NoFieldRules2()
    {
        // The fixture's database is shared by its tests: another test may have switched the module on.
        await NeverSwitchedOnAsync();

        var info = await (await EventsSutForAppAsync("field_rules_2")).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());

        Assert.That(info.Capabilities, Does.Not.Contain("field_rules").And.Not.Contain(ClientRules.FieldRules2));
    }

    [Test]
    public async Task ControlFollowUpC1_GetEvent_LimitRulesAndFollowUpDetails_OnlyToAnAnnouncingApp()
    {
        var (day, round) = await ControlRoundAsync(Shapes(
            Limit(FieldRuleCondition.GreaterThan, "25,5", FieldRuleAction.CreateFollowUp, "3;u=1;c=1;t=Ret ventil")));

        var old = (await EventFieldsForAppAsync(null, day, round)).Single(x => x.Id == round.FieldIds[0]);
        var announcing =
            (await EventFieldsForAppAsync("field_rules_2", day, round)).Single(x => x.Id == round.FieldIds[0]);

        Assert.That(old.Rules, Is.Empty, "an old app gets no limit operator");
        var rule = announcing.Rules.Single();
        Assert.That((rule.Condition, rule.ConditionValue, rule.Action),
            Is.EqualTo(((int)FieldRuleCondition.GreaterThan, "25.5", (int)FieldRuleAction.CreateFollowUp)));
        Assert.That((rule.FollowUpTitle, rule.Urgent, rule.GroupName, rule.Days),
            Is.EqualTo(("Ret ventil", true, "", 3)));
    }

    // ------------------------------------------------------------------ free photos

    [Test]
    public async Task ControlFollowUpC1_FreePhoto_StoredWithoutAField_CountsAsEvidence()
    {
        var (day, round) = await ControlRoundAsync(
            new TemplateFieldSeed(FieldTypes.Number, "Temperatur", Unit: "°C",
                Rules: [Limit(FieldRuleCondition.GreaterThan, "25", FieldRuleAction.RequirePhoto)]),
            new TemplateFieldSeed(FieldTypes.Text, "Bemærkning", FrequencyUnit: FieldFrequencyUnit.Week,
                FrequencyEvery: 1));

        var upload = await UploadFreePhotoAsync(round, slot: 4);

        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            Assert.That(await sdk.FieldValues.CountAsync(x => x.CaseId == round.CaseId && x.UploadedDataId != null),
                Is.Zero, "a free photo is on no field");
            var custom = await sdk.Cases.Where(x => x.Id == round.CaseId).Select(x => x.Custom).SingleAsync();
            Assert.That(ControlCaseEvidence.FreePhotoIds(custom),
                Is.EqualTo(new[] { int.Parse(upload.StorageId, CultureInfo.InvariantCulture) }));
        }

        await CompleteAsync(await RunnerAsync(new FakeAdhocPhotoStorage()), Completion(day, round, "", "30"));

        Assert.That((await HitsOfAsync(round.CaseId)).Single().EvidenceMissing, Is.False);
    }

    [Test]
    public async Task ControlFollowUpC1_FreePhoto_OrdinaryFormOrWithFieldId_Refused()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync(PropertyName);
        var (day, control) = await SeedControlRoundAsync(propertyId, "Hold Grænse", Shapes());
        var ordinary = await SeedOrdinaryRoundAsync(propertyId, day, Shapes());
        await SwitchOnAsync();

        await Assert.ThatAsync(() => UploadFreePhotoAsync(ordinary, slot: 1),
            Throws.TypeOf<RpcException>().With.Property(nameof(RpcException.StatusCode))
                .EqualTo(StatusCode.InvalidArgument), "an ordinary form takes no free photo");
        await Assert.ThatAsync(() => UploadFreePhotoAsync(control, slot: 1, fieldId: control.FieldIds[1]),
            Throws.TypeOf<RpcException>().With.Property(nameof(RpcException.StatusCode))
                .EqualTo(StatusCode.InvalidArgument), "a free photo names no field");
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var customs = await sdk.Cases.Where(x => x.Id == ordinary.CaseId || x.Id == control.CaseId)
            .Select(x => x.Custom).ToListAsync();
        Assert.That(customs.Select(c => SdkCaseEnvelopes.TryParse(c ?? "")?.EventPhotos?.Count ?? 0),
            Is.All.Zero, "nothing is stored");
    }
}
