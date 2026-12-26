#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Grpc.Documents;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using RpcException = global::Grpc.Core.RpcException;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Records what the app reads and writes today, before any code of release 4b exists: the fields of a day's events
/// (ListEvents, GetEvent, ListChanges), the capability handshake, a calendar file, and a completion by an old app
/// (no field 11, no request_id). Every later task reproduces these files byte for byte with the switch off, and with
/// the switch on for the ordinary form. The switch is never set here: each test seeds with the module on, as the
/// rollout needs it, then takes it back to "never set" before it reads.
/// <para>One property ("Regelgården") has a running control of a template whose fields are a Number with unit and
/// limits, a SingleSelect, a CheckBox and a Picture, with rules on the first three, and an ordinary weekly planning
/// of a form with the same field shapes. Both have an open round on the same day: the control's second weekly round,
/// a week after its start (so from 7 to 13 days ahead, inside ListChanges' window and never "now").</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class RulesBaselineRecordingTests : ControlFollowUpTestBase
{
    private const string Folder = "RulesBaseline";
    private const string Template = "template";
    private const string Ordinary = "ordinary";

    /// <summary>The four shapes of the form: rules on the Number, the SingleSelect and the CheckBox.</summary>
    private static readonly TemplateFieldSeed[] Shapes =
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
                    Condition = FieldRuleCondition.Equals, ConditionValue = ComplianceTemplateValidator.CheckBoxChecked,
                    Action = FieldRuleAction.SendReminder, ActionValue = "2"
                }
            ]),
        new(FieldTypes.Picture, "Foto")
    ];

    private sealed record Round(int TaskId, int ComplianceId, int CaseId, IReadOnlyList<int> FieldIds);

    private int _propertyId;
    private DateTime _day;
    private readonly Dictionary<string, Round> _rounds = new();

    /// <summary>Seeds the property, the control and the ordinary planning, each with its round on the same day.</summary>
    [SetUp]
    public async Task ControlAndOrdinaryRound()
    {
        _rounds.Clear();
        await UseRecordedAdhocSettingsAsync();
        _propertyId = await SeedPropertyAsync("Regelgården");

        // The control: weekly (its CheckBox is shown every week), started on the rollout's start date.
        var (checkListId, templateFields) = await SeedControlTemplateAsync(Shapes);
        var group = await SeedWorkerTagAsync("Hold Regel", _propertyId, SiteId);
        var control = await SeedRunningControlAsync(_propertyId, await TemplateOfAsync(checkListId), group);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var task = await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == control.AreaRulePlanningId);
            Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo((2, 1)), "the control is weekly");
            _day = DateTime.SpecifyKind(task.StartDate!.Value.Date.AddDays(7), DateTimeKind.Utc);
        }

        Names.Day(_day, "round day");
        var controlRound = await SeedRoundAsync(control.ItemPlanningId, _propertyId, _day);
        _rounds[Template] = new Round(control.AreaRulePlanningId, controlRound.ComplianceId, controlRound.CaseId,
            templateFields);

        // The ordinary planning: a weekly task of the ordinary form on the same day, assigned to the worker.
        var formId = await SeedOrdinaryFormAsync(Shapes);
        var board = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = _propertyId }));
        Assert.That(board.Success, Is.True, board.Message);
        var boardId = await BackendConfigurationPnDbContext!.CalendarBoards.Where(x => x.PropertyId == _propertyId)
            .Select(x => x.Id).SingleAsync();
        var created = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = _propertyId, FolderId = FolderOf(_propertyId), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel
                    { LanguageId = DanishLanguageId, Name = "Køleskab", Description = "Tjek køleskabet" }],
                EformId = formId, StartDate = _day, RepeatType = 2, RepeatEvery = 1, Status = 1,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1, BoardId = boardId,
                RepeatEndMode = 2, RepeatUntilDate = _day,
                RepeatWeekdaysCsv = Invariant((int)_day.DayOfWeek)
            }));
        Assert.That(created.Success, Is.True, created.Message);
        var ordinaryPlanning = await BackendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.Id == created.Model).Select(x => x.ItemPlanningId).SingleAsync();
        var ordinaryRound = await SeedRoundAsync(ordinaryPlanning, _propertyId, _day);
        _rounds[Ordinary] = new Round(created.Model, ordinaryRound.ComplianceId, ordinaryRound.CaseId,
            await FieldIdsOfFormAsync(formId));

        await NeverSwitchedOnAsync();
    }

    private string DayKey => _day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Invariant(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static Task AssertRecordedAsync(JsonNode? json, string name) => RecordAsync(json, Folder, name);

    /// <summary>The event's fields come in the order seeded; they are recorded as the wire's JSON.</summary>
    private Task RecordFieldsAsync(Event evt, Round round, string name)
    {
        Assert.That(evt.Fields.Select(x => x.Id), Is.EqualTo(round.FieldIds));
        return AssertRecordedAsync(ProtoJson(evt.Fields), name);
    }

    // ------------------------------------------------------------------ reads

    [TestCase(Template)]
    [TestCase(Ordinary)]
    public async Task Record_ListEvents_Fields(string form)
    {
        var round = _rounds[form];
        var listed = await (await EventsSutAsync(SiteId)).ListEvents(new ListEventsRequest
        {
            PropertyId = Invariant(_propertyId), FromDateKey = DayKey, ToDateKey = DayKey
        }, new AdhocCallContext());

        await RecordFieldsAsync(listed.Events.Single(x => x.Id == Invariant(round.TaskId)), round,
            $"ListEvents_Fields_{form}");
    }

    [TestCase(Template)]
    [TestCase(Ordinary)]
    public async Task Record_GetEvent_Fields(string form)
    {
        var round = _rounds[form];
        var got = await (await EventsSutAsync(SiteId)).GetEvent(new GetEventRequest
        {
            Key = new EventKey { EventId = Invariant(round.TaskId), PlanDayKey = DayKey, ComplianceId = round.ComplianceId }
        }, new AdhocCallContext());

        Assert.That(got.Found, Is.True);
        await RecordFieldsAsync(got.Event, round, $"GetEvent_Fields_{form}");
    }

    [Test]
    public async Task Record_GetServerInfo()
    {
        var info = await (await EventsSutAsync(SiteId)).GetServerInfo(new GetServerInfoRequest(),
            new AdhocCallContext());

        await AssertRecordedAsync(ProtoJson(info), "GetServerInfo");
    }

    /// <summary>A full snapshot of the day (no cursor): the changed events' fields come from ListChanges' own read.</summary>
    [TestCase(Template)]
    [TestCase(Ordinary)]
    public async Task Record_ListChanges_Fields(string form)
    {
        var round = _rounds[form];
        var changes = await (await EventsSutAsync(SiteId)).ListChanges(new ListChangesRequest
        {
            FromDateKey = DayKey, ToDateKey = DayKey
        }, new AdhocCallContext());

        Assert.That(changes.Reset, Is.True);
        var evt = changes.Changes.Where(x => x.KindCase == ListChange.KindOneofCase.Upserted)
            .Select(x => x.Upserted).Single(x => x.Id == Invariant(round.TaskId));
        await RecordFieldsAsync(evt, round, $"ListChanges_Fields_{form}");
    }

    // ------------------------------------------------------------------ attachments

    /// <summary>
    /// A calendar file on the control's task: its content type, file name and the SHA-256 of its bytes, and the
    /// status of index -1 and of an unknown source (99; 4 becomes FIELD_PDF in 4b).
    /// </summary>
    [Test]
    public async Task Record_GetAttachment_CalendarFile()
    {
        var taskId = _rounds[Template].TaskId;
        var bytes = Encoding.UTF8.GetBytes("%PDF-1.4\n% Regelkontrol vejledning\n%%EOF\n");
        var uploaded = await RequestAsync((IBackendConfigurationCalendarService x) => x.UploadFile(taskId,
            new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "vejledning.pdf")
            {
                Headers = new HeaderDictionary(), ContentType = "application/pdf"
            }));
        Assert.That(uploaded.Success, Is.True, uploaded.Message);

        var documents = await DocumentsSutAsync(SiteId);
        var file = await documents.GetAttachment(new GetAttachmentRequest
        {
            EventId = Invariant(taskId), Source = AttachmentSource.CalendarFile, Index = 0
        }, new AdhocCallContext());

        await AssertRecordedAsync(new JsonObject
        {
            ["ContentType"] = file.ContentType,
            ["Filename"] = file.Filename,
            ["PayloadCase"] = file.PayloadCase.ToString(),
            ["Sha256"] = Convert.ToHexStringLower(SHA256.HashData(file.Data.ToByteArray())),
            ["IndexMinusOne"] = await AttachmentStatusAsync(documents, AttachmentSource.CalendarFile, -1),
            ["UnknownSource99"] = await AttachmentStatusAsync(documents, (AttachmentSource)99, 0)
        }, "GetAttachment_CalendarFile");

        async Task<JsonNode> AttachmentStatusAsync(DocumentsGrpcService service, AttachmentSource source, int index)
        {
            try
            {
                await service.GetAttachment(new GetAttachmentRequest
                {
                    EventId = Invariant(taskId), Source = source, Index = index
                }, new AdhocCallContext());
            }
            catch (RpcException e)
            {
                return new JsonObject
                {
                    ["StatusCode"] = e.StatusCode.ToString(), ["Detail"] = e.Status.Detail
                };
            }

            return "answered";
        }
    }

    // ------------------------------------------------------------------ completion by an old app

    /// <summary>
    /// An old app completes the round (no field 11, no request_id) with answers that fire every rule: the Number
    /// above its maximum, the SingleSelect's second option ("Snavset"), the CheckBox checked, no photo. Recorded:
    /// the response and the rows written (Cases, FieldValues, Compliances, PlanningCaseSites).
    /// </summary>
    [TestCase(Template)]
    [TestCase(Ordinary)]
    public async Task Record_CompleteEvent_OldApp(string form)
    {
        var round = _rounds[form];
        var request = new CompleteEventRequest
        {
            EventId = Invariant(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(_day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = "Fundet utæt", DoneAtUserModifiable = DayKey
        };
        request.FieldValues.AddRange(new[] { "9,5", "1", "1" }.Select((value, i) =>
            new FieldValueWrite { FieldId = round.FieldIds[i], Value = value }));

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(request, new AdhocCallContext());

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

        await AssertRecordedAsync(json, $"CompleteEvent_OldApp_{form}");
    }
}
