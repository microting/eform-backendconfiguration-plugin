#nullable enable
// The folder is Rules/, the namespace is part 3's: NewTableGuard exempts exactly that namespace, and the fixtures
// of part 4 read ControlTaskLinks. A fixture whose own class name starts with ControlFollowUp is also exempt from
// PartFourTableGuard; a RulesBaseline fixture is not.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Security;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.ControlRules;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// One field of a seeded form, as the template editor writes it: its SDK type name, Danish label, "Påkrævet", the
/// Danish option texts of a SingleSelect / MultiSelect in display order (their keys are "1", "2", ... in that order,
/// as the template service gives keys), the rules, a Number's unit, limits and decimals, and "Vis feltet".
/// </summary>
public sealed record TemplateFieldSeed(string FieldType, string Label, bool Required = false,
    IReadOnlyList<string>? Options = null,
    IReadOnlyList<ComplianceFieldRuleModel>? Rules = null, string? Unit = null, string? Min = null, string? Max = null,
    int? Decimals = null,
    FieldFrequencyUnit? FrequencyUnit = null, int? FrequencyEvery = null);

/// <summary>
/// The tenant of the part 4b fixtures (rules when a worker answers, follow-ups and reminders):
/// <see cref="ComplianceStatusTestBase"/> plus the app's two gRPC services built as DI builds them, and control
/// template forms and ordinary forms with the same field shapes. Task 0 builds it with today's services only; a
/// later task adds the optional service it brings to <see cref="EventsSutAsync"/> / <see cref="DocumentsSutAsync"/>.
/// <para>A recording of these fixtures lives in <c>TestData/&lt;folder&gt;/</c>. <see cref="RecordAsync"/> compares
/// with it and fails when it is missing; FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes it (as
/// <see cref="ControlSetsRecording"/> does).</para>
/// </summary>
public abstract partial class ControlFollowUpTestBase : ComplianceStatusTestBase
{
    /// <summary>The minimum app versions the tenant's plugin settings hold, so GetServerInfo carries both.</summary>
    protected const string MinAppVersionAndroid = "3.4.0";

    protected const string MinAppVersionIos = "3.5.0";

    private static readonly JsonFormatter ProtoFormatter =
        new(JsonFormatter.Settings.Default.WithPreserveProtoFieldNames(true));

    /// <summary>The scopes of the services handed out by the Sut methods, disposed after each test.</summary>
    private readonly List<AsyncServiceScope> _sutScopes = [];

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
        ControlRulesRegistrations.Add(services);
    }

    [TearDown]
    public async Task DisposeSutScopes()
    {
        foreach (var scope in _sutScopes)
        {
            await scope.DisposeAsync();
        }

        _sutScopes.Clear();
    }

    // ------------------------------------------------------------------ the app's services

    /// <summary>
    /// The app's Events service for the worker <paramref name="sdkSiteId"/>, as DI builds it: the real property
    /// access (PropertyWorkers), the real properties service, the round-fields service, the plugin settings
    /// (minimum app versions), the facts of control fields (part 4b) and a fake S3. A new request scope, so new
    /// contexts; it lives until the test ends. <paramref name="pluginDbContext"/> replaces the service's own plugin
    /// context (a fixture that makes its reads fail). The rule run (part 4b) is the scope's own, sharing the
    /// service's plugin context as in a request, unless <paramref name="controlRuleRunner"/> replaces it;
    /// <paramref name="logger"/> replaces the service's logger. With <paramref name="ruleConsequences"/> false the
    /// scope's rule run writes hits only and makes no follow-ups or reminders (Task 6's scope).
    /// </summary>
    protected async Task<EventsGrpcService> EventsSutAsync(int sdkSiteId,
        BackendConfigurationPnDbContext? pluginDbContext = null, IControlRuleRunner? controlRuleRunner = null,
        ILogger<EventsGrpcService>? logger = null, bool ruleConsequences = true)
    {
        var sp = await NewSutScopeAsync();
        var settings = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        settings.Value.Returns(new BackendConfigurationBaseSettings
        {
            MinAppVersionAndroid = MinAppVersionAndroid, MinAppVersionIos = MinAppVersionIos
        });
        return new EventsGrpcService(
            sp.GetRequiredService<IBackendConfigurationCalendarService>(),
            RealPropertiesService(sp, settings),
            new BackendConfigurationUserPropertyAccess(sp.GetRequiredService<BackendConfigurationPnDbContext>()),
            await SiteResolverAsync(sdkSiteId),
            sp.GetRequiredService<IEFormCoreService>(),
            pluginDbContext ?? sp.GetRequiredService<BackendConfigurationPnDbContext>(),
            sp.GetRequiredService<ItemsPlanningPnDbContext>(),
            sp.GetRequiredService<IEventDeployService>(),
            logger ?? sp.GetRequiredService<ILogger<EventsGrpcService>>(),
            appSettings: settings,
            roundFieldsService: sp.GetRequiredService<IRoundFieldsService>(),
            controlFormFields: sp.GetRequiredService<IControlFormFields>(),
            controlRuleRunner: controlRuleRunner ?? (ruleConsequences
                ? sp.GetRequiredService<IControlRuleRunner>()
                : new ControlRuleRunner(sp.GetRequiredService<BackendConfigurationPnDbContext>(),
                    sp.GetRequiredService<IEFormCoreService>(), sp.GetRequiredService<IControlFormFields>(),
                    sp.GetRequiredService<ILogger<ControlRuleRunner>>())))
        {
            PutFileToS3StorageAsync = (_, _, _) => Task.CompletedTask
        };
    }

    /// <summary>
    /// The real properties service: ListChanges names the worker's properties with it, and the fixtures' own
    /// registration is a substitute that answers nothing.
    /// </summary>
    private static BackendConfigurationPropertiesService RealPropertiesService(IServiceProvider sp,
        IPluginDbOptions<BackendConfigurationBaseSettings> settings) => new(
        sp.GetRequiredService<IEFormCoreService>(), sp.GetRequiredService<IUserService>(),
        sp.GetRequiredService<BackendConfigurationPnDbContext>(),
        sp.GetRequiredService<IBackendConfigurationLocalizationService>(),
        sp.GetRequiredService<ItemsPlanningPnDbContext>(), settings,
        sp.GetRequiredService<ILogger<BackendConfigurationPropertiesService>>(),
        Substitute.For<ITailBiteSetupService>());

    /// <summary>
    /// The app's Documents service for the worker <paramref name="sdkSiteId"/>, as DI builds it, with the SDK core and
    /// the facts of control fields (part 4b). The test tenant has no bucket: a SOP is read from
    /// <paramref name="storage"/> (by stored name); without it the tenant keeps no files, as its SDK's s3Enabled says.
    /// <paramref name="pluginDbContext"/> replaces the service's own plugin context (a fixture that makes its reads
    /// fail).
    /// </summary>
    protected async Task<DocumentsGrpcService> DocumentsSutAsync(int sdkSiteId,
        IReadOnlyDictionary<string, byte[]>? storage = null, BackendConfigurationPnDbContext? pluginDbContext = null)
    {
        var sp = await NewSutScopeAsync();
        return new DocumentsGrpcService(
            sp.GetRequiredService<IBackendConfigurationCalendarService>(),
            new BackendConfigurationUserPropertyAccess(sp.GetRequiredService<BackendConfigurationPnDbContext>()),
            await SiteResolverAsync(sdkSiteId),
            pluginDbContext ?? sp.GetRequiredService<BackendConfigurationPnDbContext>(),
            sp.GetRequiredService<IEFormCoreService>(),
            sp.GetRequiredService<IControlFormFields>(),
            sp.GetRequiredService<ILogger<DocumentsGrpcService>>())
        {
            StorageEnabledAsync = _ => Task.FromResult(storage != null),
            // As the bucket answers: a missing object is S3's 404.
            GetFileAsync = (_, name) => storage!.TryGetValue(name, out var bytes)
                ? Task.FromResult<Stream>(new MemoryStream(bytes))
                : throw new Amazon.S3.AmazonS3Exception($"{name} not found") { StatusCode = System.Net.HttpStatusCode.NotFound }
        };
    }

    private async Task<IServiceProvider> NewSutScopeAsync()
    {
        var scope = await RequestAsync((IServiceScopeFactory x) => Task.FromResult(x.CreateAsyncScope()));
        _sutScopes.Add(scope);
        return scope.ServiceProvider;
    }

    /// <summary>The app's login of the worker: the site and its language.</summary>
    private async Task<IGrpcSiteResolver> SiteResolverAsync(int sdkSiteId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var languageId = await sdk.Sites.Where(x => x.Id == sdkSiteId).Select(x => x.LanguageId).SingleAsync();
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(Task.FromResult(sdkSiteId));
        resolver.GetSiteLanguageIdAsync(Arg.Any<int?>()).Returns(Task.FromResult<int?>(languageId));
        return resolver;
    }

    // ------------------------------------------------------------------ forms

    /// <summary>
    /// A control template ("Planlagt kontrol") with the fields in order, written through part 2's template service,
    /// so its form, options and FieldRules rows are the ones the editor writes. Returns its form (CheckListId) and
    /// the field ids in the order given.
    /// </summary>
    protected async Task<(int CheckListId, IReadOnlyList<int> FieldIds)> SeedControlTemplateAsync(
        params TemplateFieldSeed[] fields)
    {
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = "Regelkontrol", Type = ControlTemplateType.ScheduledControl
        }));
        Assert.That(created.Success, Is.True, created.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
        model.Fields = fields.Select(ToFieldModel).ToList();
        var saved = await TemplatesAsync(x => x.UpdateAsync(model.Id, model));
        Assert.That(saved.Success, Is.True, saved.Message);

        var stored = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
        var fieldIds = stored.Fields.OrderBy(x => x.DisplayIndex).Select(x => x.FieldId!.Value).ToList();
        Assert.That(fieldIds, Has.Count.EqualTo(fields.Length));
        return (await CheckListOfAsync(created.Model), fieldIds);
    }

    /// <summary>The template row of a form made by <see cref="SeedControlTemplateAsync"/>.</summary>
    protected async Task<int> TemplateOfAsync(int checkListId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.Where(x => x.CheckListId == checkListId).Select(x => x.Id).SingleAsync();
    }

    private ComplianceFieldModel ToFieldModel(TemplateFieldSeed seed) => new()
    {
        FieldType = seed.FieldType, Required = seed.Required,
        Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = seed.Label }],
        Options = (seed.Options ?? []).Select(text => new ComplianceOptionModel
        {
            Texts = [new ComplianceOptionTextModel { LanguageId = DanishLanguageId, Text = text }]
        }).ToList(),
        UnitName = seed.Unit, MinValue = seed.Min, MaxValue = seed.Max, DecimalCount = seed.Decimals,
        FrequencyUnit = seed.FrequencyUnit, FrequencyEvery = seed.FrequencyEvery,
        Rules = (seed.Rules ?? []).ToList()
    };

    /// <summary>
    /// An ordinary form ("Regelform", not a template): made from XML by the SDK as every other eForm, with the same
    /// field shapes in the same order (type, label, required, options, unit, limits, decimals, "Vis feltet").
    /// Rules cannot be stored on it. Returns its id.
    /// </summary>
    protected async Task<int> SeedOrdinaryFormAsync(params TemplateFieldSeed[] fields)
    {
        var items = string.Concat(fields.Select((field, i) => DataItemXml(field, i + 1)));
        var xml = $"""
            <?xml version='1.0' encoding='UTF-8'?>
            <Main>
              <Id>1</Id><Repeated>0</Repeated><Label>Regelform</Label>
              <StartDate>2017-07-07</StartDate><EndDate>2117-07-07</EndDate><Language>da</Language>
              <MultiApproval>false</MultiApproval><FastNavigation>false</FastNavigation>
              <Review>false</Review><Summary>false</Summary><DisplayOrder>0</DisplayOrder>
              <ElementList><Element type='DataElement'>
                <Id>1</Id><Label>Regelform</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>0</DisplayOrder><ReviewEnabled>false</ReviewEnabled><ManualSync>false</ManualSync>
                <ExtraFieldsEnabled>false</ExtraFieldsEnabled><DoneButtonDisabled>false</DoneButtonDisabled>
                <ApprovalEnabled>false</ApprovalEnabled>
                <DataItemList>{items}</DataItemList>
              </Element></ElementList>
            </Main>
            """;
        var core = await SdkAsync();
        var formId = await core.TemplateCreate(await core.TemplateFromXml(xml));

        await using var sdk = core.DbContextHelper.GetDbContext();
        foreach (var field in fields.Where(x => x.FrequencyUnit != null))
        {
            var updated = await sdk.Fields
                .Where(f => sdk.CheckLists.Any(page => page.Id == f.CheckListId && page.ParentId == formId)
                            && sdk.FieldTranslations.Any(t => t.FieldId == f.Id && t.Text == field.Label))
                .ExecuteUpdateAsync(x => x
                    .SetProperty(f => f.FrequencyUnit, field.FrequencyUnit)
                    .SetProperty(f => f.FrequencyEvery, field.FrequencyEvery));
            Assert.That(updated, Is.EqualTo(1), $"one field \"{field.Label}\" on the form");
        }

        return formId;
    }

    /// <summary>The field ids of a form's page, in display order.</summary>
    protected async Task<IReadOnlyList<int>> FieldIdsOfFormAsync(int formId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await (from f in sdk.Fields
                      join page in sdk.CheckLists on f.CheckListId equals page.Id
                      where page.ParentId == formId
                      orderby f.DisplayIndex
                      select f.Id).ToListAsync();
    }

    private static string DataItemXml(TemplateFieldSeed field, int order)
    {
        var parts = field.FieldType switch
        {
            FieldTypes.Number =>
                $"<MinValue>{Escape(field.Min)}</MinValue><MaxValue>{Escape(field.Max)}</MaxValue><Value/>"
                + $"<DecimalCount>{field.Decimals ?? 0}</DecimalCount><UnitName>{Escape(field.Unit)}</UnitName>",
            FieldTypes.CheckBox => "<DefaultValue>false</DefaultValue><Selected>false</Selected>",
            FieldTypes.SingleSelect or FieldTypes.MultiSelect => "<KeyValuePairList>" + string.Concat(
                (field.Options ?? []).Select((text, i) =>
                    $"<KeyValuePair><Key>{i + 1}</Key><Value>{Escape(text)}</Value>"
                    + $"<Selected>false</Selected><DisplayOrder>{i + 1}</DisplayOrder></KeyValuePair>"))
                + "</KeyValuePairList>",
            FieldTypes.Text => "<Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled><Split>false</Split><Value/>",
            _ => ""
        };
        return $"""
            <DataItem type='{field.FieldType}'>
              <Id>{order}</Id><Label>{Escape(field.Label)}</Label><Description><![CDATA[]]></Description>
              <DisplayOrder>{order}</DisplayOrder>{parts}<ReadOnly>false</ReadOnly>
              <Mandatory>{(field.Required ? "true" : "false")}</Mandatory><Color>e8eaf6</Color>
            </DataItem>
            """;
    }

    private static string Escape(string? text) => SecurityElement.Escape(text ?? string.Empty);

    // ------------------------------------------------------------------ rounds

    /// <summary>A seeded round of a task: its task, compliance and case, and its form's field ids in order.</summary>
    protected sealed record SeededRound(int TaskId, int ComplianceId, int CaseId, IReadOnlyList<int> FieldIds);

    /// <summary>
    /// The four shapes of Task 0's recordings (<c>RulesBaselineRecordingTests</c>, TestData/RulesBaseline): a
    /// Number with unit and limits, a SingleSelect, a weekly CheckBox and a Picture; rules on the first three.
    /// </summary>
    protected static readonly TemplateFieldSeed[] RulesBaselineShapes =
    [
        new(FieldTypes.Number, "Temperatur", Required: true, Unit: "°C", Min: "2", Max: "8", Decimals: 1,
            Rules:
            [
                new ComplianceFieldRuleModel
                    { Condition = FieldRuleCondition.OutsideLimits, Action = FieldRuleAction.CreateFollowUp, ActionValue = "3" },
                new ComplianceFieldRuleModel
                    { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequirePhoto }
            ]),
        new(FieldTypes.SingleSelect, "Tilstand", Options: ["Ren", "Snavset"],
            Rules:
            [
                new ComplianceFieldRuleModel
                    { Condition = FieldRuleCondition.Equals, ConditionValue = "2", Action = FieldRuleAction.RequireComment }
            ]),
        new(FieldTypes.CheckBox, "Utæt", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1,
            Rules:
            [
                new ComplianceFieldRuleModel
                {
                    Condition = FieldRuleCondition.Equals,
                    ConditionValue = BackendConfiguration.Pn.Services.ComplianceTemplates.ComplianceTemplateValidator
                        .CheckBoxChecked,
                    Action = FieldRuleAction.SendReminder, ActionValue = "2"
                }
            ]),
        new(FieldTypes.Picture, "Foto")
    ];

    /// <summary>
    /// Task 0's seed, as <c>RulesBaselineRecordingTests</c> makes it, so a fixture can compare with its recordings:
    /// "Regelgården" with a running weekly control of <see cref="RulesBaselineShapes"/> and an ordinary weekly
    /// planning of a form of the same shapes, each with its open round on the control's second weekly round. The
    /// switch ends "never set".
    /// </summary>
    protected async Task<(int PropertyId, DateTime Day, SeededRound Template, SeededRound Ordinary)>
        SeedRulesBaselineAsync()
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Regelgården");
        var (day, template) = await SeedControlRoundAsync(propertyId, "Hold Regel", RulesBaselineShapes);
        var ordinary = await SeedOrdinaryRoundAsync(propertyId, day, RulesBaselineShapes);
        await NeverSwitchedOnAsync();
        return (propertyId, day, template, ordinary);
    }

    /// <summary>
    /// A running weekly control of a template of <paramref name="fields"/> on the property, for a new group of the
    /// tenant's worker, and its open round a week after its start; the day is named "round day".
    /// </summary>
    protected async Task<(DateTime Day, SeededRound Round)> SeedControlRoundAsync(int propertyId, string groupName,
        params TemplateFieldSeed[] fields)
    {
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(fields);
        var group = await SeedWorkerTagAsync(groupName, propertyId, SiteId);
        var control = await SeedRunningControlAsync(propertyId, await TemplateOfAsync(checkListId), group);
        DateTime day;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var task = await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == control.AreaRulePlanningId);
            Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo((2, 1)), "the control is weekly");
            day = DateTime.SpecifyKind(task.StartDate!.Value.Date.AddDays(7), DateTimeKind.Utc);
        }

        Names.Day(day, "round day");
        var round = await SeedRoundAsync(control.ItemPlanningId, propertyId, day);
        return (day, new SeededRound(control.AreaRulePlanningId, round.ComplianceId, round.CaseId, fieldIds));
    }

    /// <summary>
    /// An ordinary weekly task ("Køleskab") of a form of <paramref name="fields"/> on the property's board "Tavle",
    /// assigned to the tenant's worker, with its open round on <paramref name="day"/> only.
    /// </summary>
    protected async Task<SeededRound> SeedOrdinaryRoundAsync(int propertyId, DateTime day,
        params TemplateFieldSeed[] fields)
    {
        var formId = await SeedOrdinaryFormAsync(fields);
        var board = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = propertyId }));
        Assert.That(board.Success, Is.True, board.Message);
        var boardId = await BackendConfigurationPnDbContext!.CalendarBoards.Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).SingleAsync();
        var created = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = propertyId, FolderId = FolderOf(propertyId), ItemPlanningTagId = HeadlineTagId,
                Translates = [new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                    { LanguageId = DanishLanguageId, Name = "Køleskab", Description = "Tjek køleskabet" }],
                EformId = formId, StartDate = day, RepeatType = 2, RepeatEvery = 1, Status = 1,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1, BoardId = boardId,
                RepeatEndMode = 2, RepeatUntilDate = day,
                RepeatWeekdaysCsv = ((int)day.DayOfWeek).ToString(CultureInfo.InvariantCulture)
            }));
        Assert.That(created.Success, Is.True, created.Message);
        var planning = await BackendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.Id == created.Model).Select(x => x.ItemPlanningId).SingleAsync();
        var round = await SeedRoundAsync(planning, propertyId, day);
        return new SeededRound(created.Model, round.ComplianceId, round.CaseId, await FieldIdsOfFormAsync(formId));
    }

    /// <summary>The app's day key of a date.</summary>
    protected static string DayKeyOf(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The fields ListEvents sends for the round's task on its day.</summary>
    protected async Task<IReadOnlyList<FormField>> ListEventsFieldsAsync(int propertyId, DateTime day,
        SeededRound round)
    {
        var listed = await (await EventsSutAsync(SiteId)).ListEvents(new ListEventsRequest
        {
            PropertyId = propertyId.ToString(CultureInfo.InvariantCulture),
            FromDateKey = DayKeyOf(day), ToDateKey = DayKeyOf(day)
        }, new AdhocCallContext());
        return listed.Events.Single(x => x.Id == round.TaskId.ToString(CultureInfo.InvariantCulture)).Fields;
    }

    /// <summary>The fields GetEvent sends for the round.</summary>
    protected async Task<IReadOnlyList<FormField>> GetEventFieldsAsync(DateTime day, SeededRound round)
    {
        var got = await (await EventsSutAsync(SiteId)).GetEvent(new GetEventRequest
        {
            Key = new EventKey
            {
                EventId = round.TaskId.ToString(CultureInfo.InvariantCulture), PlanDayKey = DayKeyOf(day),
                ComplianceId = round.ComplianceId
            }
        }, new AdhocCallContext());
        Assert.That(got.Found, Is.True);
        return got.Event.Fields;
    }

    /// <summary>The fields a full ListChanges snapshot of the day (no cursor) sends for the round's task.</summary>
    protected async Task<IReadOnlyList<FormField>> ListChangesFieldsAsync(DateTime day, SeededRound round)
    {
        var changes = await (await EventsSutAsync(SiteId)).ListChanges(new ListChangesRequest
        {
            FromDateKey = DayKeyOf(day), ToDateKey = DayKeyOf(day)
        }, new AdhocCallContext());
        Assert.That(changes.Reset, Is.True);
        return changes.Changes.Where(x => x.KindCase == ListChange.KindOneofCase.Upserted)
            .Select(x => x.Upserted)
            .Single(x => x.Id == round.TaskId.ToString(CultureInfo.InvariantCulture)).Fields;
    }

    // ------------------------------------------------------------------ recordings

    /// <summary>
    /// A proto message as the wire's JSON (Google.Protobuf JsonFormatter, proto field names, default values left
    /// out, as on the wire), with every id written as a token of <paramref name="ids"/> by first-seen order, every
    /// date named by <see cref="FieldFrequencyTestBase.Names"/>, an Event's version as its time and its etag as
    /// "&lt;etag&gt;". Unnamed dates throw.
    /// </summary>
    private protected JsonNode ProtoJson(IMessage message, RowWriter? ids = null) =>
        NameProto(JsonNode.Parse(ProtoFormatter.Format(message))!, message.Descriptor.Name, ids ?? new RowWriter(),
            message.Descriptor.Name)!;

    /// <summary>Several messages of one kind as a JSON array of <see cref="ProtoJson"/>, sharing one set of tokens.</summary>
    private protected JsonArray ProtoJson(IEnumerable<IMessage> messages, RowWriter? ids = null)
    {
        var shared = ids ?? new RowWriter();
        return new JsonArray(messages.Select(x => (JsonNode?)ProtoJson(x, shared)).ToArray());
    }

    private JsonNode? NameProto(JsonNode? node, string type, RowWriter ids, string where)
    {
        switch (node)
        {
            case JsonObject json:
                var named = new JsonObject();
                foreach (var (key, value) in json)
                {
                    named[key] = NameProtoMember(key, value, type, ids, $"{where}.{key}");
                }

                return named;
            case JsonArray list:
                return new JsonArray(list.Select(x => NameProto(x, type, ids, where)).ToArray());
            case JsonValue value when value.TryGetValue<string>(out var text):
                return Names.Text(text, where);
            default:
                return node?.DeepClone();
        }
    }

    private JsonNode? NameProtoMember(string key, JsonNode? value, string type, RowWriter ids, string where)
    {
        // The message type of a nested member, so "id" is told apart by its owner.
        var memberType = key switch
        {
            "fields" => "FormField",
            "attachments" => "Attachment",
            "event" or "upserted" => "Event",
            "removed" or "key" => "EventKey",
            "properties" => "Property",
            "boards" => "Board",
            _ => type
        };
        var kind = (memberType, key) switch
        {
            ("FormField", "id") => "Field",
            ("Attachment", "id") => "AreaRulePlanningFile",
            ("Event", "id") or (_, "event_id") => "AreaRulePlanning",
            ("Property", "id") or (_, "property_id") => "Property",
            ("Board", "id") or (_, "board_id") => "CalendarBoard",
            (_, "compliance_id") => "Compliance",
            (_, "microting_sdk_case_id") => "Case",
            (_, "eform_id") => "CheckList",
            _ => null
        };
        if (kind != null && value is JsonValue id)
        {
            var number = id.TryGetValue<string>(out var digits)
                ? long.Parse(digits, CultureInfo.InvariantCulture)
                : id.GetValue<long>();
            return number == 0 ? 0 : ids.Token(kind, number);
        }

        if (memberType == "Event" && key == "version" && value is JsonValue version)
        {
            var micros = long.Parse(version.GetValue<string>(), CultureInfo.InvariantCulture);
            return Names.Time(DateTime.UnixEpoch.AddMicroseconds(micros), where);
        }

        if (memberType == "Event" && key == "etag") return "<etag>";
        return NameProto(value, memberType, ids, where);
    }

    /// <summary>
    /// The rows of <paramref name="query"/> as the recordings write them (<see cref="RowWriter"/>: every mapped
    /// column, ids as tokens of <paramref name="ids"/>, dates named), with the dates inside texts named too.
    /// </summary>
    private protected async Task<JsonArray> RowsOfAsync<T>(DbContext context, IQueryable<T> query, RowWriter ids)
        where T : class =>
        new((await query.AsNoTracking().ToListAsync())
            .Select(x => (JsonNode?)NameTexts(ids.Row(context, x), typeof(T).Name)).ToArray());

    private JsonNode? NameTexts(JsonNode? node, string where) => node switch
    {
        JsonObject json => new JsonObject(json.Select(x =>
            KeyValuePair.Create(x.Key, NameTexts(x.Value, $"{where}.{x.Key}")))),
        JsonArray list => new JsonArray(list.Select(x => NameTexts(x, where)).ToArray()),
        JsonValue value when value.TryGetValue<string>(out var text) => Names.Text(UnixTimes().Replace(text,
            m => $"{m.Groups[1].Value}\"{Names.Time(DateTime.UnixEpoch.AddSeconds(
                long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)), where)}\""), where),
        _ => node?.DeepClone()
    };

    /// <summary>A Unix time in the case envelope (<c>Case.Custom</c>), e.g. <c>"ts_unix":1798624800</c>.</summary>
    [GeneratedRegex("(\"[a-z_]*ts_unix\":)(\\d+)")]
    private static partial Regex UnixTimes();

    /// <summary>
    /// Compares <paramref name="actual"/> with <c>TestData/&lt;folder&gt;/&lt;name&gt;.json</c>; a missing file
    /// fails. FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files (<see cref="ControlSetsRecording"/>).
    /// </summary>
    protected static Task RecordAsync(JsonNode? actual, string folder, string name) =>
        ControlSetsRecording.AssertAsync(actual, folder, name, RecordingAnchor);
}
