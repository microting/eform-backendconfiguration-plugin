#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The Status tab's service (p4s3) with the module switched on: which rounds a control has, how they count per set,
/// property, group, area and control, and the round panel. "Today" is pinned (<see cref="Today"/>) and every round
/// is dated relative to it, so no test depends on the day it runs.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusServiceTests : ComplianceStatusTestBase
{
    /// <summary>A Wednesday, well in the past: every round below is seeded around it.</summary>
    private static readonly DateTime Today = new(2025, 2, 12, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime January = D(2025, 1, 1);
    private static readonly DateTime JanuaryEnd = D(2025, 1, 31);

    private sealed record Control(int SetId, int LinkId, int PlanningId, int TaskId, int TemplateId, int Property);

    // ------------------------------------------------------------------ helpers

    private Task<T> StatusAsync<T>(Func<IComplianceStatusService, Task<T>> call) =>
        RequestAsync((IComplianceStatusService x) =>
        {
            ((ComplianceStatusService)x).UtcNow = () => Today.AddHours(10);
            return call(x);
        });

    /// <summary>A running control on the tenant's property, in a set of its own.</summary>
    private async Task<Control> ControlAsync(string name, int? property = null)
    {
        var propertyId = property ?? PropertyId;
        var group = await SeedWorkerTagAsync($"Hold {name}", propertyId, SiteId);
        var template = await TemplateAsync(name, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        var (linkId, planningId, taskId) = await SeedRunningControlAsync(propertyId, template, group);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setId = await (from link in db.ControlTaskLinks
                           join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                           where link.Id == linkId
                           select rollout.ControlSetId).SingleAsync();
        return new Control(setId, linkId, planningId, taskId, template, propertyId);
    }

    /// <summary>
    /// A second link on the control's key pointing at the tenant's ordinary weekly task (made here), as an own
    /// points part or a later generation would be.
    /// </summary>
    private async Task<int> ExtraLinkAsync(Control control, ControlTaskPart part, int generation, ControlState state)
    {
        await CreateWeeklyTaskAsync(D(2024, 11, 5), D(2025, 6, 24));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var main = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == control.LinkId);
        var link = new ControlTaskLink
        {
            ControlRolloutId = main.ControlRolloutId, PropertyId = main.PropertyId,
            ControlTemplateId = main.ControlTemplateId, PropertyLocationId = main.PropertyLocationId,
            LocationKey = main.LocationKey, Part = part, Generation = generation, State = state,
            AreaRulePlanningId = TaskId, ItemPlanningId = PlanningId, WrittenName = main.WrittenName,
            LastChange = ControlChange.New
        };
        await link.Create(db);
        return link.Id;
    }

    private async Task<ControlStatusSetModel> SetAsync(int setId, DateTime from, DateTime to)
    {
        var answer = await StatusAsync(x => x.GetSetAsync(setId, from, to, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    private async Task<ControlRoundsModel> RoundsAsync(int linkId, DateTime from, DateTime to)
    {
        var answer = await StatusAsync(x => x.GetRoundsAsync(linkId, from, to, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    private static IEnumerable<ControlStatusControlModel> ControlsOf(ControlStatusSetModel set) =>
        set.Properties.SelectMany(p => p.Groups)
            .SelectMany(g => g.Controls.Concat(g.Areas.SelectMany(a => a.Controls)));

    private static ControlStatusControlModel OnlyControl(ControlStatusSetModel set) => ControlsOf(set).Single();

    private async Task<int> OpenAdhocTaskAsync(int propertyId, AdhocTaskStatus status = AdhocTaskStatus.New)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = new AdhocTaskEntity
        {
            Title = "Opfølgning", PropertyId = propertyId, Status = status,
            Completed = status == AdhocTaskStatus.Done, Archived = status == AdhocTaskStatus.Archived,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await task.Create(db);
        return task.Id;
    }

    private async Task HitAsync(Control control, (int ComplianceId, int CaseId) round, int fieldId, int? adhocTaskId,
        string text = "Afvigelse")
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new ControlRuleHit
        {
            ControlTaskLinkId = control.LinkId, PropertyId = control.Property, ComplianceId = round.ComplianceId,
            MicrotingSdkCaseId = round.CaseId, FieldId = fieldId, FieldRuleId = 0,
            Action = FieldRuleAction.CreateFollowUp, Source = ControlHitSource.Office, AdhocTaskId = adhocTaskId,
            Text = text, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(db);
    }

    private async Task<int> FieldOfAsync(int templateId, string label)
    {
        var checkListId = await CheckListOfAsync(templateId);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await (from field in sdk.Fields
                      join page in sdk.CheckLists on field.CheckListId equals page.Id
                      join text in sdk.FieldTranslations on field.Id equals text.FieldId
                      where page.ParentId == checkListId && text.Text == label
                      select field.Id).FirstAsync();
    }

    /// <summary>
    /// The #1371 shape on a seeded round: the round's own case retracted, another worker's case under the same
    /// PlanningCase done, and the Compliance row soft-deleted.
    /// </summary>
    private async Task CompletedByAnotherWorkerAsync((int ComplianceId, int CaseId) round, int otherSiteId,
        DateTime doneAt)
    {
        doneAt = DateTime.SpecifyKind(doneAt, DateTimeKind.Utc);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var own = await sdk.Cases.SingleAsync(x => x.Id == round.CaseId);
        own.WorkflowState = Constants.WorkflowStates.Retracted;
        await own.Update(sdk);
        var other = new Case
        {
            SiteId = otherSiteId, Status = 100, DoneAt = doneAt, DoneAtUserModifiable = doneAt,
            CheckListId = own.CheckListId, WorkflowState = Constants.WorkflowStates.Created
        };
        await sdk.Cases.AddAsync(other);
        await sdk.SaveChangesAsync();

        await using var ip = CreateFreshItemsPlanningDbContext();
        var ownSite = await ip.PlanningCaseSites.SingleAsync(x => x.MicrotingSdkCaseId == round.CaseId
            && x.WorkflowState != Constants.WorkflowStates.Removed);
        await ip.PlanningCaseSites.AddAsync(new PlanningCaseSite
        {
            PlanningId = ownSite.PlanningId, PlanningCaseId = ownSite.PlanningCaseId, MicrotingSdkSiteId = otherSiteId,
            MicrotingSdkeFormId = ownSite.MicrotingSdkeFormId, MicrotingSdkCaseId = other.Id, Status = 100,
            MicrotingSdkCaseDoneAt = doneAt, WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ip.SaveChangesAsync();

        await using var bc = CreateFreshBackendConfigurationDbContext();
        var compliance = await bc.Compliances.SingleAsync(x => x.Id == round.ComplianceId);
        await compliance.Delete(bc);
    }

    // ------------------------------------------------------------------ the rounds a control has

    [Test]
    public async Task Rounds_OnlyOfTheSetsPlannings()
    {
        var control = await ControlAsync("Vandsystem");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8));
        // An ordinary task on the same property, with a round in the same period.
        await CreateWeeklyTaskAsync(D(2024, 11, 5), D(2025, 6, 24));
        await SeedRoundAsync(PlanningId, PropertyId, D(2025, 1, 14));

        var rounds = await RoundsAsync(control.LinkId, January, JanuaryEnd);
        Assert.That(rounds.Rounds.Select(x => x.Date), Is.EqualTo(new[] { D(2025, 1, 8) }));
        var numbers = OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd)).Numbers;
        Assert.That((numbers.Done, numbers.Due), Is.EqualTo((0, 1)));
    }

    [Test]
    public async Task Rounds_DecemberRoundDoneInJanuary_CountsInDecember()
    {
        var control = await ControlAsync("Gyllebeholder");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2024, 12, 10), done: true,
            doneAt: D(2025, 1, 3).AddHours(9));

        var december = await RoundsAsync(control.LinkId, D(2024, 12, 1), D(2024, 12, 31));
        Assert.That(december.Rounds, Has.Count.EqualTo(1));
        Assert.That(december.Rounds[0].Done, Is.True);
        Assert.That(december.Rounds[0].DoneDate, Is.EqualTo(D(2025, 1, 3)));
        var numbers = OnlyControl(await SetAsync(control.SetId, D(2024, 12, 1), D(2024, 12, 31))).Numbers;
        Assert.That((numbers.Done, numbers.Due, numbers.Percent), Is.EqualTo((1, 1, (int?)100)));

        Assert.That((await RoundsAsync(control.LinkId, January, JanuaryEnd)).Rounds, Is.Empty,
            "the round counts in the period of its deadline, not of its done date");
    }

    /// <summary>Review Focus 1: a January round done on 30 December counts as done in January.</summary>
    [Test]
    public async Task Rounds_DoneBeforePeriodStart_DeadlineInPeriod_Included()
    {
        var control = await ControlAsync("Foderanlæg");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true,
            doneAt: D(2024, 12, 30).AddHours(9));

        var rounds = await RoundsAsync(control.LinkId, January, JanuaryEnd);
        Assert.That(rounds.Rounds, Has.Count.EqualTo(1));
        Assert.That((rounds.Rounds[0].Done, rounds.Rounds[0].DoneDate), Is.EqualTo((true, (DateTime?)D(2024, 12, 30))));
        var numbers = OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd)).Numbers;
        Assert.That((numbers.Done, numbers.Due), Is.EqualTo((1, 1)));
    }

    /// <summary>#1371: the round done by another assigned worker is done, by that worker.</summary>
    [Test]
    public async Task Rounds_DoneByAnotherWorker_IsDone()
    {
        var control = await ControlAsync("Brandslukker");
        var anna = await SeedSiteAsync("Anna Marie Hansen", control.Property);
        var round = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8));
        await CompletedByAnotherWorkerAsync(round, anna, D(2025, 1, 8).AddHours(11));

        var rounds = await RoundsAsync(control.LinkId, January, JanuaryEnd);
        Assert.That(rounds.Rounds, Has.Count.EqualTo(1));
        Assert.That((rounds.Rounds[0].Done, rounds.Rounds[0].WorkerInitials), Is.EqualTo((true, (string?)"AH")));
        var numbers = OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd)).Numbers;
        Assert.That((numbers.Done, numbers.Due), Is.EqualTo((1, 1)));
    }

    /// <summary>#1325: a missed round of a task whose overdue rounds are not shown is not a round here either.</summary>
    [Test]
    public async Task Rounds_HiddenOverdue_Absent()
    {
        var control = await ControlAsync("Skadedyr");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true);
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 15));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == control.TaskId)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.ComplianceEnabled, false));
        }

        var rounds = await RoundsAsync(control.LinkId, January, JanuaryEnd);
        Assert.That(rounds.Rounds.Select(x => x.Date), Is.EqualTo(new[] { D(2025, 1, 8) }));
        var numbers = OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd)).Numbers;
        Assert.That((numbers.Done, numbers.Due, numbers.NotDone), Is.EqualTo((1, 1, 0)));
    }

    // ------------------------------------------------------------------ the set

    [Test]
    public async Task GetSet_CountsPerControl_LateIsDone_OwnPointsRolledIn()
    {
        var control = await ControlAsync("Vaskeplads");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true);
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 15), done: true,
            doneAt: D(2025, 1, 24).AddHours(9));
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 22));
        // A round dated today and not done is not due yet.
        await SeedRoundAsync(control.PlanningId, control.Property, Today);
        await ExtraLinkAsync(control, ControlTaskPart.OwnPoints, 1, ControlState.Running);
        await SeedRoundAsync(PlanningId, PropertyId, D(2025, 1, 21));

        var set = await SetAsync(control.SetId, January, Today);
        var row = OnlyControl(set);
        Assert.That(row.LinkId, Is.EqualTo(control.LinkId), "the own points roll into their main control");
        Assert.That((row.Numbers.Done, row.Numbers.Due, row.Numbers.NotDone, row.Numbers.Percent,
            row.Numbers.ControlPoints), Is.EqualTo((2, 4, 2, (int?)50, 1)));
        Assert.That(row.StateText, Is.EqualTo("Kører"));
        Assert.That((set.Numbers.Done, set.Numbers.Due, set.PropertyCount), Is.EqualTo((2, 4, 1)));
        Assert.That((await RoundsAsync(control.LinkId, January, Today)).Rounds.Select(x => x.Date),
            Is.EqualTo(new[] { Today, D(2025, 1, 22), D(2025, 1, 21), D(2025, 1, 15), D(2025, 1, 8) }),
            "newest first, the own points' round included");
    }

    /// <summary>Review Focus 3 through the service: generation 1's rounds count under the recreated control.</summary>
    [Test]
    public async Task GetSet_ClosedAndRecreated_KeepsHistory()
    {
        var control = await ControlAsync("Gylletank");
        await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == control.LinkId)
                .ExecuteUpdateAsync(x => x.SetProperty(l => l.State, ControlState.Closed));
        }

        var recreated = await ExtraLinkAsync(control, ControlTaskPart.Main, 2, ControlState.Running);
        await SeedRoundAsync(PlanningId, PropertyId, D(2025, 1, 21));

        var row = OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd));
        Assert.That(row.LinkId, Is.EqualTo(recreated), "the control is its newest generation");
        Assert.That((row.Numbers.Done, row.Numbers.Due, row.Numbers.ControlPoints), Is.EqualTo((1, 2, 1)));
        Assert.That(row.StateText, Is.EqualTo("Kører"));
        Assert.That((await RoundsAsync(recreated, January, JanuaryEnd)).Rounds, Has.Count.EqualTo(2));
    }

    /// <summary>
    /// A set expects a stable the property does not have: a grey row under the template's top-level group, which a
    /// template in a subfolder rolls up to.
    /// </summary>
    [Test]
    public async Task GetSet_MissingStableArea_GreyRow()
    {
        var property = await SeedPropertyAsync("Nordgården");
        var group = await SeedWorkerTagAsync("Hold Nord", property, SiteId);
        var whole = await TemplateAsync("Vandprøve", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        var perStable = await TemplateAsync("Staldklima", new SeedField("Temperatur", FieldFrequencyUnit.Week, 1));
        int top, sub;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var topFolder = new ControlFolder { Name = "Kontrolplan", CreatedByUserId = 1, UpdatedByUserId = 1 };
            await topFolder.Create(db);
            var middle = new ControlFolder
                { Name = "Stalde", ParentId = topFolder.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await middle.Create(db);
            var subFolder = new ControlFolder
                { Name = "Klima", ParentId = middle.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await subFolder.Create(db);
            top = topFolder.Id;
            sub = subFolder.Id;
            await db.ControlTemplates.Where(x => x.Id == perStable)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, sub));
            await db.ControlTemplates.Where(x => x.Id == whole)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, sub));
        }

        var setId = await SetWithAsync("Nordsæt", (whole, ControlAppliesTo.Property),
            (perStable, ControlAppliesTo.EachStable));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, property));
        var run = await StartRunAsync(rolloutId);
        var ran = await RunPropertyAsync(rolloutId, run.RunId, property);
        Assert.That(ran.Success, Is.True, ran.Message);

        var set = await SetAsync(setId, January, JanuaryEnd);
        var groupRow = set.Properties.Single().Groups.Single();
        Assert.That((groupRow.FolderId, groupRow.Name), Is.EqualTo((top, "Kontrolplan")),
            "a template in a subfolder rolls up to the top-level folder");
        Assert.That(groupRow.Controls.Select(x => x.Name), Is.EqualTo(new[] { "Vandprøve" }));
        var missing = groupRow.Areas.Single();
        Assert.That((missing.Missing, missing.Name, missing.PropertyLocationId), Is.EqualTo((true, "Stald", (int?)null)));
        Assert.That(set.PropertyCount, Is.EqualTo(1));

        // With a stable the grey row goes: the area is there (its control comes with the next run).
        await PlaceAsync(property, PropertyLocationKind.Stable, "Stald 1");
        var after = await SetAsync(setId, January, JanuaryEnd);
        Assert.That(after.Properties.Single().Groups.Single().Areas.Where(a => a.Missing), Is.Empty);
    }

    [Test]
    public async Task GetSet_OpenFollowUps_OnlyOpenTasksWithHits()
    {
        var control = await ControlAsync("Rengøring");
        var field = await FieldOfAsync(control.TemplateId, "Aflæst");
        var first = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true);
        var second = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 15), done: true);
        var open = await OpenAdhocTaskAsync(control.Property);
        var done = await OpenAdhocTaskAsync(control.Property, AdhocTaskStatus.Done);
        await OpenAdhocTaskAsync(control.Property); // an M6 follow-up: no hit
        await HitAsync(control, first, field, open);
        await HitAsync(control, second, field, done);

        var set = await SetAsync(control.SetId, January, JanuaryEnd);
        Assert.That(OnlyControl(set).Numbers.OpenFollowUps, Is.EqualTo(1));
        Assert.That(set.Numbers.OpenFollowUps, Is.EqualTo(1));
        // Counted now, not per period.
        var later = await SetAsync(control.SetId, D(2025, 2, 1), Today);
        Assert.That(OnlyControl(later).Numbers.OpenFollowUps, Is.EqualTo(1));
    }

    [Test]
    public async Task List_LockedFirst_ThenByName()
    {
        var beta = await NewSetAsync("Beta");
        var alfa = await NewSetAsync("alfa");
        var locked = await NewSetAsync("Zeta");
        await LockSetAsync(locked);
        var second = await SeedPropertyAsync("Østergården");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var rollout = await RolloutAsync(alfa);
            var other = await RolloutAsync(alfa);
            foreach (var (rolloutId, propertyId) in new[] { (rollout, PropertyId), (rollout, second), (other, second) })
            {
                await new ControlRolloutProperty
                    { ControlRolloutId = rolloutId, PropertyId = propertyId, CreatedByUserId = 1, UpdatedByUserId = 1 }
                    .Create(db);
            }
        }

        var answer = await StatusAsync(x => x.ListAsync(January, JanuaryEnd, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        Assert.That(answer.Model.Select(x => (x.SetId, x.IsLocked)),
            Is.EqualTo(new[] { (locked, true), (alfa, false), (beta, false) }));
        Assert.That(answer.Model.Select(x => x.PropertyCount), Is.EqualTo(new[] { 0, 2, 0 }),
            "distinct live properties of the set's rollouts");
    }

    // ------------------------------------------------------------------ the round panel

    [Test]
    public async Task GetRounds_RegistrarDeviationInitials_AndCanRegister()
    {
        var control = await ControlAsync("Kølerum");
        var anna = await SeedSiteAsync("anna hansen", control.Property);
        var field = await FieldOfAsync(control.TemplateId, "Aflæst");
        var byApp = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 8), done: true, siteId: anna);
        var byOffice = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 15), done: true);
        var missed = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 22));
        var dueToday = await SeedRoundAsync(control.PlanningId, control.Property, Today);
        var followUp = await OpenAdhocTaskAsync(control.Property);
        await HitAsync(control, byOffice, field, followUp, "Utæt ventil");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new ControlOfficeRegistration
            {
                MicrotingSdkCaseId = byOffice.CaseId, RegisteredByUserId = 1, RegisteredByName = "Karen Kontor",
                RegisteredAt = D(2025, 1, 16), CreatedByUserId = 1, UpdatedByUserId = 1
            }.Create(db);
        }

        var model = await RoundsAsync(control.LinkId, January, Today);
        Assert.That((model.LinkId, model.ControlName, model.PropertyName),
            Is.EqualTo((control.LinkId, "Kølerum", "Testgården")));
        Assert.That(model.SubControls.Select(x => (x.FieldId, x.Label)), Is.EqualTo(new[] { (field, "Aflæst") }));
        Assert.That(model.Rounds.Select(x => x.ComplianceId),
            Is.EqualTo(new[] { dueToday.ComplianceId, missed.ComplianceId, byOffice.ComplianceId, byApp.ComplianceId }),
            "newest first");

        var today = model.Rounds[0];
        Assert.That((today.Date, today.Due, today.Done, today.CanRegister), Is.EqualTo((Today, false, false, false)),
            "a round dated today is not due yet");

        var missedRow = model.Rounds.Single(x => x.ComplianceId == missed.ComplianceId);
        Assert.That((missedRow.Due, missedRow.Done, missedRow.CanRegister, missedRow.WorkerInitials),
            Is.EqualTo((true, false, true, (string?)null)));

        var office = model.Rounds.Single(x => x.ComplianceId == byOffice.ComplianceId);
        Assert.That((office.Done, office.RegisteredByOffice, office.RegisteredByName, office.WorkerInitials,
            office.CanRegister), Is.EqualTo((true, true, (string?)"Karen Kontor", (string?)"MM", false)));
        var deviation = office.Deviations.Single();
        Assert.That((deviation.FieldId, deviation.FieldLabel, deviation.Text, deviation.AdhocTaskId, deviation.Open),
            Is.EqualTo((field, "Aflæst", (string?)"Utæt ventil", (int?)followUp, true)));
        Assert.That(office.RemindOn, Is.Null);

        var app = model.Rounds.Single(x => x.ComplianceId == byApp.ComplianceId);
        Assert.That((app.Done, app.DoneDate, app.WorkerInitials, app.RegisteredByOffice, app.RegisteredByName),
            Is.EqualTo((true, (DateTime?)D(2025, 1, 8), (string?)"AH", false, (string?)null)));
        Assert.That(app.Deviations, Is.Empty);

        // A closed control takes no registration.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == control.LinkId)
                .ExecuteUpdateAsync(x => x.SetProperty(l => l.State, ControlState.Closed));
        }

        Assert.That((await RoundsAsync(control.LinkId, January, Today)).Rounds.Any(x => x.CanRegister), Is.False);
    }

    /// <summary>
    /// "Udfør fra kontoret" is offered only for a deployed round of a control that still has its task: not for a round
    /// whose case was never deployed, and for no round once the task is deleted outside Compliance.
    /// </summary>
    [Test]
    public async Task GetRounds_CanRegister_FalseForUndeployedCaseAndDeletedOutside()
    {
        var control = await ControlAsync("Ventilation");
        var deployed = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 15));
        var undeployed = await SeedRoundAsync(control.PlanningId, control.Property, D(2025, 1, 22));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Compliances.Where(x => x.Id == undeployed.ComplianceId)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.MicrotingSdkCaseId, 0));
        }

        var rounds = (await RoundsAsync(control.LinkId, January, JanuaryEnd)).Rounds;
        Assert.That(rounds.Single(x => x.ComplianceId == deployed.ComplianceId).CanRegister, Is.True);
        var never = rounds.Single(x => x.ComplianceId == undeployed.ComplianceId);
        Assert.That((never.Due, never.Done, never.CanRegister), Is.EqualTo((true, false, false)),
            "a round with no deployed case");

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == control.TaskId)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.That(OnlyControl(await SetAsync(control.SetId, January, JanuaryEnd)).StateText,
            Is.EqualTo("Slettet uden for Compliance"));
        var afterDelete = (await RoundsAsync(control.LinkId, January, JanuaryEnd)).Rounds;
        Assert.That(afterDelete.Single(x => x.ComplianceId == deployed.ComplianceId).Due, Is.True);
        Assert.That(afterDelete.Any(x => x.CanRegister), Is.False, "the task is deleted outside Compliance");
    }

    /// <summary>A control on a property removed since is not found, as it is not in the set's tree either.</summary>
    [Test]
    public async Task GetRounds_RemovedProperty_Answers404()
    {
        var property = await SeedPropertyAsync("Vestgården");
        var control = await ControlAsync("Gødningslager", property);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == property)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        }

        Assert.That(await StatusOfAsync(() => StatusAsync(x => x.GetRoundsAsync(control.LinkId, January, JanuaryEnd,
            CancellationToken.None))), Is.EqualTo(404));
        Assert.That((await SetAsync(control.SetId, January, JanuaryEnd)).Properties, Is.Empty);
    }

    [Test]
    public async Task InvalidPeriod_Answers400()
    {
        var control = await ControlAsync("Periode");
        foreach (var (from, to) in new[] { (D(2025, 2, 1), D(2025, 1, 31)), (D(1999, 12, 31), D(2025, 1, 31)) })
        {
            var calls = new Func<IComplianceStatusService, Task>[]
            {
                x => x.ListAsync(from, to, CancellationToken.None),
                x => x.GetSetAsync(control.SetId, from, to, CancellationToken.None),
                x => x.GetRoundsAsync(control.LinkId, from, to, CancellationToken.None)
            };
            foreach (var call in calls)
            {
                ComplianceRequestException? error = null;
                try
                {
                    await StatusAsync(async x =>
                    {
                        await call(x);
                        return 0;
                    });
                }
                catch (ComplianceRequestException e)
                {
                    error = e;
                }

                Assert.That(error, Is.Not.Null, $"{from:yyyy-MM-dd}..{to:yyyy-MM-dd} was accepted");
                Assert.That((error!.StatusCode, error.ErrorKeys.Single()),
                    Is.EqualTo((400, ComplianceStatusErrors.InvalidPeriod)), $"{from:yyyy-MM-dd}..{to:yyyy-MM-dd}");
            }
        }

        Assert.That(Danish(ComplianceStatusErrors.InvalidPeriod), Is.EqualTo("Vælg en gyldig periode"));
        // 2000-01-01 itself and a one-day period are valid.
        var answer = await StatusAsync(x => x.ListAsync(D(2000, 1, 1), D(2000, 1, 1), CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
    }

    [Test]
    public async Task UnknownSetOrControl_Answers404()
    {
        Assert.That(await StatusOfAsync(() => StatusAsync(x => x.GetSetAsync(999999, January, JanuaryEnd,
            CancellationToken.None))), Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => StatusAsync(x => x.GetRoundsAsync(999999, January, JanuaryEnd,
            CancellationToken.None))), Is.EqualTo(404));
    }

    [Test]
    public async Task SwitchedOff_Answers404()
    {
        await SwitchOffAsync();
        Assert.That(await StatusOfAsync(() => StatusAsync(x => x.ListAsync(January, JanuaryEnd,
            CancellationToken.None))), Is.EqualTo(404));
    }

    private static string Danish(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith("localization.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var json = System.Text.Json.JsonDocument.Parse(stream);
        return json.RootElement.EnumerateArray().Single(x => x.GetProperty("Key").GetString() == key)
            .GetProperty("LocalizedValue").GetProperty("da").GetString()!;
    }
}
