namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.GrpcServices;
using global::Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using SdkField = Microting.eForm.Infrastructure.Models.Field;

/// <summary>
/// Saving a round that leaves fields out: a left-out field has no value row and gets no value, from the app,
/// the calendar or the web form. A value the app sends for it anyway is ignored, logged with case and field
/// id only, and the save succeeds.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencySaveTests : FieldFrequencyRoundTestBase
{
    [Test]
    public async Task CompleteEvent_LeftOutNumberField_GetsNoEmptyValue()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        // An earlier read made the empty answer rows; the number field is left out after it.
        await ReadFormAsync(round.MicrotingSdkCaseId);
        await LeaveOutAsync(round, "Måleraflæsning");

        var completed = await CompleteInAppAsync(round, ("Initialer", "MM"));

        Assert.That(completed.Event, Is.Not.Null);
        Assert.That(await AnswersAsync(round.MicrotingSdkCaseId), Does.Contain("Måleraflæsning = null"),
            "a due number field gets \"\" on completion; a left-out one keeps no value");
    }

    [Test]
    public async Task CompleteEvent_ValueForLeftOutField_IsIgnoredAndSucceeds()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        // The row exists (read before), so only the left-out check keeps the value out.
        await ReadFormAsync(round.MicrotingSdkCaseId);
        await LeaveOutAsync(round, "Bemærkning");

        var completed = await CompleteInAppAsync(round, ("Bemærkning", UnloggedAnswer), ("Initialer", "MM"));

        Assert.That(completed.Event, Is.Not.Null);
        var answers = await AnswersAsync(round.MicrotingSdkCaseId);
        Assert.That(answers, Does.Contain("Bemærkning = null"));
        Assert.That(answers, Does.Contain("Initialer = \"MM\""));
        AssertIgnoredValueLogged(round, "Bemærkning", "CompleteEvent");
    }

    [Test]
    public async Task SetFieldValue_LeftOutField_SucceedsWithoutWriting()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round, "Bemærkning");
        Logged.Clear();

        var legacy = await SaveInAppAsync(round, "Bemærkning", UnloggedAnswer);
        var first = await SetFieldValueAsync(round, "Bemærkning", UnloggedAnswer, "req-left-out-1");
        var again = await SetFieldValueAsync(round, "Bemærkning", UnloggedAnswer, "req-left-out-1");

        Assert.That(legacy.Event, Is.Not.Null);
        Assert.That(first.Event, Is.Not.Null);
        Assert.That(again.Event, Is.Not.Null);
        Assert.That(again.Replayed, Is.True, "a repeat of the same request is answered from its request id");
        Assert.That((await AnswersAsync(round.MicrotingSdkCaseId)).Where(x => x.StartsWith("Bemærkning =")),
            Is.Empty);
        AssertIgnoredValueLogged(round, "Bemærkning", "SetFieldValue");
        Assert.That(Logged.Count(x => x.Contains("EventsGrpcService.SetFieldValue: ignored a value")), Is.EqualTo(2),
            "the legacy request and the first one; the repeat is answered from its request id");
    }

    /// <summary>A task without frequencies, with the round-fields service registered: saving is as today.</summary>
    [Test]
    public async Task NoFrequencies_SetFieldValueAndCompleteEvent_WriteAndReplayAsToday()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(1));
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        var round = await RoundAsync(Tue(1));
        await ReadFormAsync(round.MicrotingSdkCaseId);

        var first = await SetFieldValueAsync(round, "Bemærkning", "Kladde", "req-plain-1");
        var again = await SetFieldValueAsync(round, "Bemærkning", "Kladde", "req-plain-1");
        var complete = new CompleteEventRequest
        {
            EventId = EventIdText, Completed = true, CompletedBy = "Mads Medarbejder", ComplianceId = round.Id,
            MicrotingSdkCaseId = round.MicrotingSdkCaseId, ClientTsUnix = ClientTs(round),
            DoneAtUserModifiable = Key(round.Deadline), RequestId = "req-plain-complete"
        };
        complete.FieldValues.Add(new FieldValueWrite { FieldId = Fields["Initialer"], Value = "MM" });
        var completed = await RequestAsync((EventsGrpcService x) => x.CompleteEvent(complete, new AdhocCallContext()));
        var completedAgain = await RequestAsync((EventsGrpcService x) =>
            x.CompleteEvent(complete, new AdhocCallContext()));

        Assert.That(first.Replayed, Is.False);
        Assert.That(again.Replayed, Is.True);
        Assert.That(completed.Replayed, Is.False);
        Assert.That(completedAgain.Replayed, Is.True);
        Assert.That(await AnswersAsync(round.MicrotingSdkCaseId), Is.EqualTo(new[]
        {
            "Bemærkning = \"Kladde\"", "Måleraflæsning = \"\"", "Utæt = null", "Initialer = \"MM\""
        }));
        Assert.That(await CaseStatusAsync(round), Is.EqualTo(100));
        Assert.That(Logged.Where(x => x.Contains("ignored a value")), Is.Empty);
    }

    [Test]
    public async Task SetFieldValue_UnknownField_StillReturnsNotFound()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round, "Bemærkning");

        var error = await Assert.ThrowsAsync<RpcException>(async () => await RequestAsync((EventsGrpcService x) =>
            x.SetFieldValue(new SetFieldValueRequest
            {
                EventId = EventIdText, FieldId = 999999, Value = "x",
                ComplianceId = round.Id, MicrotingSdkCaseId = round.MicrotingSdkCaseId
            }, new AdhocCallContext())));

        Assert.That(error!.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [TestCase(false, "Initialer", TestName = "ToggleComplete_OnlyRequiredFieldLeftOut_CompletesInPlace")]
    [TestCase(true, "Underskrift", TestName = "ToggleComplete_LeftOutGroupWithRequiredChild_CompletesInPlace")]
    public async Task ToggleComplete_RequiredLeftOut_CompletesInPlace(bool inAGroup, string leftOut)
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync(inAGroup ? RequiredField.InAGroup : RequiredField.OnThePage);
        await LeaveOutAsync(round, leftOut);

        var result = await ToggleCompleteAsync(round);

        Assert.That(result.RequiresForm, Is.False);
        Assert.That(await CaseStatusAsync(round), Is.EqualTo(100));
    }

    [Test]
    public async Task ToggleComplete_RequiredFieldDue_StillOpensForm()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round, "Bemærkning", "Utæt");

        var result = await ToggleCompleteAsync(round);

        Assert.That(result.RequiresForm, Is.True);
        Assert.That(await CaseStatusAsync(round), Is.Not.EqualTo(100));
    }

    [Test]
    public async Task WebSave_LeftOutFields_GetNoValues()
    {
        var (round, _) = await TwoRoundsWithFrequencyAsync();
        await LeaveOutAsync(round, "Bemærkning", "Måleraflæsning");

        // The web form: read the case, fill in every field it shows, save.
        var read = await RequestAsync((IBackendConfigurationCompliancesService x) => x.Read(round.MicrotingSdkCaseId));
        Assert.That(read.Success, Is.True, read.Message);
        var shown = read.Model.ElementList.SelectMany(FieldsOf).ToList();
        Assert.That(shown.Select(x => x.Label), Is.EquivalentTo(new[] { "Utæt", "Initialer" }));
        var saved = await RequestAsync((IBackendConfigurationCompliancesService x) => x.Update(new ReplyRequest
        {
            Id = round.MicrotingSdkCaseId, Label = "web", DoneAt = round.Deadline.AddHours(10),
            IsDoneAtEditable = true, ExtraId = round.Id, SiteId = SiteId,
            ElementList = read.Model.ElementList.Select(element => new CaseEditRequest
            {
                Id = element.Id, Fields = FieldsOf(element).Select(Answer).ToList(), GroupFields = [],
                ElementList = []
            }).ToList()
        }));

        Assert.That(saved.Success, Is.True, saved.Message);
        var answers = await AnswersAsync(round.MicrotingSdkCaseId);
        Assert.That(answers.Where(x => x.StartsWith("Bemærkning =") || x.StartsWith("Måleraflæsning =")), Is.Empty,
            string.Join("; ", answers));
        Assert.That(answers, Does.Contain("Initialer = \"MM\""));
        Assert.That(answers, Does.Contain("Utæt = \"checked\""));

        static CaseEditRequestField Answer(SdkField field) => new()
        {
            FieldType = field.FieldType,
            FieldValues = [new CaseEditRequestFieldValue
            {
                FieldId = field.FieldValues[0].Id, FieldType = field.FieldType,
                Value = field.FieldType == "CheckBox" ? "checked" : "MM"
            }]
        };
    }

    private static IEnumerable<SdkField> FieldsOf(Element element) => element switch
    {
        CheckListValue clv => clv.DataItemList.OfType<SdkField>()
            .Concat((clv.DataItemGroupList ?? []).SelectMany(g => g.DataItemList.OfType<SdkField>())),
        DataElement de => de.DataItemList.OfType<SdkField>()
            .Concat((de.DataItemGroupList ?? []).SelectMany(g => g.DataItemList.OfType<SdkField>())),
        GroupElement ge => ge.ElementList.SelectMany(FieldsOf),
        _ => []
    };

    private Task<SetFieldValueResponse> SetFieldValueAsync(Compliance round, string field, string value,
        string requestId) =>
        RequestAsync((EventsGrpcService x) => x.SetFieldValue(new SetFieldValueRequest
        {
            EventId = EventIdText, FieldId = Fields[field], Value = value, ClientTsUnix = ClientTs(round),
            ComplianceId = round.Id, MicrotingSdkCaseId = round.MicrotingSdkCaseId, RequestId = requestId
        }, new AdhocCallContext()));

    private async Task<Infrastructure.Models.Calendar.CalendarToggleCompleteResult> ToggleCompleteAsync(
        Compliance round)
    {
        var result = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, round.Id, Key(round.Deadline)));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<int?> CaseStatusAsync(Compliance round)
    {
        await using var sdk = (await GetCore()).DbContextHelper.GetDbContext();
        return await sdk.Cases.AsNoTracking().Where(x => x.Id == round.MicrotingSdkCaseId).Select(x => x.Status)
            .SingleAsync();
    }
}
