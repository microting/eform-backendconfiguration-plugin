#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>
/// R4, the area of an Adhoc task made from Compliance (ny): CreateFollowUp takes an optional shared area (live and open
/// on the property, module on) and keeps it beside the task (<see cref="AdhocTaskPlace"/>), never as an Adhoc area;
/// a rule's follow-up, from the app or the office, carries its control's area. Without an area everything is as
/// before: no row, no Adhoc area.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpAreaTests : ControlFollowUpTestBase
{
    private const int NumberField = 0;

    private const int CheckBoxField = 2;

    private static readonly string[] AllFire = ["9,5", "1", "1"];

    // ------------------------------------------------------------------ helpers

    /// <summary>A property (module on) with an open stable "Stald 1" made in "Områder".</summary>
    private async Task<(int PropertyId, int AreaId)> PropertyWithAreaAsync(string name)
    {
        await UseRecordedAdhocSettingsAsync();
        await SwitchOnAsync();
        var propertyId = await SeedPropertyAsync(name);
        return (propertyId, await PlaceAsync(propertyId, PropertyLocationKind.Stable, "Stald 1"));
    }

    private Task<AdhocTaskModel> CreateFollowUpAsync(AdhocFollowUpCreateModel model) =>
        RequestAsync((IBackendConfigurationAdhocService x) => x.CreateFollowUp(model));

    private static AdhocFollowUpCreateModel FollowUp(int propertyId, int? areaId, string sourceRef) => new()
    {
        SourceRef = sourceRef, PropertyId = propertyId, Title = "Gelænder løst", PropertyLocationId = areaId
    };

    private async Task<List<AdhocTaskPlace>> PlacesOfAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AdhocTaskPlaces.AsNoTracking().Where(x => x.AdhocTaskId == taskId).ToListAsync();
    }

    private async Task<int?> AdhocAreaOfAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AdhocTasks.Where(x => x.Id == taskId).Select(x => x.AreaId).SingleAsync();
    }

    private async Task<int> TaskCountAsync(string sourceRef)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AdhocTasks.CountAsync(x => x.SourceRef == sourceRef);
    }

    /// <summary>
    /// A running weekly control of the baseline's form for a new group of the tenant's worker, on
    /// <paramref name="areaId"/> (or on the property), and a round of it a week or more in the past.
    /// </summary>
    private async Task<(DateTime Day, SeededRound Round, int LinkId)> PastControlRoundAsync(int propertyId,
        int? areaId)
    {
        var (checkListId, fieldIds) = await SeedControlTemplateAsync(RulesBaselineShapes);
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", propertyId, SiteId);
        var control = await SeedRunningControlAsync(propertyId, await TemplateOfAsync(checkListId), group, areaId);
        DateTime day;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var task = await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == control.AreaRulePlanningId);
            day = DateTime.SpecifyKind(task.StartDate!.Value.Date.AddDays(7), DateTimeKind.Utc);
        }

        while (day >= DateTime.UtcNow.Date.AddDays(-7))
        {
            day = day.AddDays(-7);
        }

        var (complianceId, caseId) = await SeedRoundAsync(control.ItemPlanningId, propertyId, day);
        return (day, new SeededRound(control.AreaRulePlanningId, complianceId, caseId, fieldIds), control.LinkId);
    }

    /// <summary>A new app's completion of the round in which every rule fires.</summary>
    private async Task CompleteAllFireAsync(DateTime day, SeededRound round)
    {
        var request = new CompleteEventRequest
        {
            EventId = InvariantDigits(round.TaskId), Completed = true, CompletedBy = "Mads Medarbejder",
            ComplianceId = round.ComplianceId, MicrotingSdkCaseId = round.CaseId,
            ClientTsUnix = new DateTimeOffset(day.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            Comment = "", DoneAtUserModifiable = DayKeyOf(day), RulesAware = true
        };
        request.FieldValues.AddRange(AllFire.Select((value, i) => new FieldValueWrite
        {
            FieldId = round.FieldIds[i], Value = value
        }));
        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(request, new AdhocCallContext());
        Assert.That(response.Event.Completed, Is.True, "the completion is never refused");
    }

    /// <summary>The tasks of the round's follow-up hits (the rule's and, from the office, the deviation's).</summary>
    private async Task<List<int>> FollowUpTaskIdsAsync(int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking()
            .Where(x => x.MicrotingSdkCaseId == caseId && x.AdhocTaskId != null)
            .Select(x => x.AdhocTaskId!.Value).Distinct().OrderBy(x => x).ToListAsync();
    }

    // ------------------------------------------------------------------ CreateFollowUp

    [Test]
    public async Task ControlFollowUpArea_Create_OpenArea_KeptBesideTheTask_NoAdhocArea()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 1");

        var task = await CreateFollowUpAsync(FollowUp(propertyId, areaId, "r4-open"));

        var places = await PlacesOfAsync(task.Id);
        Assert.That(places.Select(x => x.PropertyLocationId), Is.EqualTo(new[] { areaId }));
        Assert.That(await AdhocAreaOfAsync(task.Id), Is.Null, "Adhoc has no area of its own");
        Assert.That(task.AreaId, Is.Null);
    }

    [Test]
    public async Task ControlFollowUpArea_Create_NoArea_NoRow_AsBefore()
    {
        var (propertyId, _) = await PropertyWithAreaAsync("Områdegården 2");

        var task = await CreateFollowUpAsync(FollowUp(propertyId, null, "r4-none"));

        Assert.That(await PlacesOfAsync(task.Id), Is.Empty);
        Assert.That(await AdhocAreaOfAsync(task.Id), Is.Null);
    }

    [Test]
    public async Task ControlFollowUpArea_Create_Repeat_ReturnsTheFirstTask_NoSecondRow()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 3");

        var first = await CreateFollowUpAsync(FollowUp(propertyId, areaId, "r4-repeat"));
        var again = await CreateFollowUpAsync(FollowUp(propertyId, areaId, "r4-repeat"));

        Assert.That(again.Id, Is.EqualTo(first.Id));
        Assert.That(await PlacesOfAsync(first.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ControlFollowUpArea_Create_AreaOfAnotherProperty_Refused_NothingWritten()
    {
        var (propertyId, _) = await PropertyWithAreaAsync("Områdegården 4");
        var (_, otherArea) = await PropertyWithAreaAsync("Områdegården 5");

        var refused = await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateFollowUpAsync(FollowUp(propertyId, otherArea, "r4-other")));

        Assert.That(refused!.ParamName, Is.EqualTo(nameof(AdhocFollowUpCreateModel.PropertyLocationId)));
        Assert.That(await TaskCountAsync("r4-other"), Is.Zero);
    }

    [Test]
    public async Task ControlFollowUpArea_Create_ClosedOrRemovedArea_Refused()
    {
        var (propertyId, closed) = await PropertyWithAreaAsync("Områdegården 6");
        var removed = await PlaceAsync(propertyId, PropertyLocationKind.Room, "Værksted");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyLocations.Where(x => x.Id == closed)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, DateTime.UtcNow));
            await db.PropertyLocations.Where(x => x.Id == removed)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, "removed"));
        }

        foreach (var (areaId, sourceRef) in new[] { (closed, "r4-closed"), (removed, "r4-removed") })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CreateFollowUpAsync(FollowUp(propertyId, areaId, sourceRef)),
                sourceRef);
            Assert.That(await TaskCountAsync(sourceRef), Is.Zero, sourceRef);
        }
    }

    [Test]
    public async Task ControlFollowUpArea_Create_ModuleOff_AreaRefused_WithoutAreaAsBefore()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 7");
        await SwitchOffAsync();
        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                CreateFollowUpAsync(FollowUp(propertyId, areaId, "r4-off")));
            Assert.That(await TaskCountAsync("r4-off"), Is.Zero);

            var task = await CreateFollowUpAsync(FollowUp(propertyId, null, "r4-off-none"));
            Assert.That(await PlacesOfAsync(task.Id), Is.Empty);
        }
        finally
        {
            await SwitchOnAsync();
        }
    }

    // ------------------------------------------------------------------ rule follow-ups

    [Test]
    public async Task ControlFollowUpArea_Rule_ControlOnArea_TaskCarriesTheArea()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 8");
        var (day, round, _) = await PastControlRoundAsync(propertyId, areaId);

        await CompleteAllFireAsync(day, round);

        var taskId = (await FollowUpTaskIdsAsync(round.CaseId)).Single();
        Assert.That((await PlacesOfAsync(taskId)).Select(x => x.PropertyLocationId), Is.EqualTo(new[] { areaId }));
        Assert.That(await AdhocAreaOfAsync(taskId), Is.Null);
    }

    [Test]
    public async Task ControlFollowUpArea_Rule_ControlOnProperty_NoArea()
    {
        var (propertyId, _) = await PropertyWithAreaAsync("Områdegården 9");
        var (day, round, _) = await PastControlRoundAsync(propertyId, null);

        await CompleteAllFireAsync(day, round);

        var taskId = (await FollowUpTaskIdsAsync(round.CaseId)).Single();
        Assert.That(await PlacesOfAsync(taskId), Is.Empty);
    }

    [Test]
    public async Task ControlFollowUpArea_Rule_AreaClosedSince_FollowUpMadeWithoutArea()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 10");
        var (day, round, _) = await PastControlRoundAsync(propertyId, areaId);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyLocations.Where(x => x.Id == areaId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, DateTime.UtcNow));
        }

        await CompleteAllFireAsync(day, round);

        var taskId = (await FollowUpTaskIdsAsync(round.CaseId)).Single();
        Assert.That(await PlacesOfAsync(taskId), Is.Empty, "a closed area is not offered, so the task has none");
    }

    [Test]
    public async Task ControlFollowUpArea_Office_ControlOnArea_EveryFollowUpCarriesTheArea()
    {
        var (propertyId, areaId) = await PropertyWithAreaAsync("Områdegården 11");
        var (_, round, _) = await PastControlRoundAsync(propertyId, areaId);
        var worker = await SeedSiteAsync("Ole Medarbejder", propertyId);
        var model = new OfficeRegistrationModel
        {
            SiteId = worker, DoneDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc),
            Note = "Ringet til værkføreren",
            Answers =
            [
                new OfficeRegistrationAnswerModel
                {
                    FieldId = round.FieldIds[NumberField], Value = "9,5", Deviation = true,
                    DeviationNote = "Måleren viser for meget"
                },
                new OfficeRegistrationAnswerModel { FieldId = round.FieldIds[1], Value = "2" },
                new OfficeRegistrationAnswerModel { FieldId = round.FieldIds[CheckBoxField], Value = "checked" }
            ]
        };

        await RequestAsync((IUserService user) =>
        {
            user.GetCurrentUserFullName().Returns(Task.FromResult("Ole Kontor"));
            return Task.FromResult(0);
        });
        var answer = await RequestAsync((IComplianceOfficeRegistrationService x) =>
            x.RegisterAsync(round.ComplianceId, model, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);

        var taskIds = await FollowUpTaskIdsAsync(round.CaseId);
        Assert.That(taskIds, Has.Count.EqualTo(2), "the office's deviation and the rule's follow-up");
        foreach (var taskId in taskIds)
        {
            Assert.That((await PlacesOfAsync(taskId)).Select(x => x.PropertyLocationId),
                Is.EqualTo(new[] { areaId }), $"task {taskId}");
        }
    }
}
