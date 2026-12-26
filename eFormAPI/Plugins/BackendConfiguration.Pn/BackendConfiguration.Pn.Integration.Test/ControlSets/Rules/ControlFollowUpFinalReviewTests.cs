#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Part 4b's final review, fix wave 1. I1: an info text (None), an SOP (ShowPdf) and a signature are not checks, so
/// neither the Status tab's "Delkontroller" nor the 4c control report's rows list them. I2: a rule follow-up of an app
/// completion that failed is owed on the Status tab (<c>FollowUpsPending</c>), and the retry ("Opret opfølgninger
/// igen") makes it; a reminder recorded while the reminder gate is off is not owed (it waits by design, I7).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpFinalReviewTests : ControlFollowUpTestBase
{
    /// <summary>The baseline's three rule fields and Picture, then the three field types that are not checks.</summary>
    private static readonly TemplateFieldSeed[] ShapesWithNonChecks =
    [
        ..RulesBaselineShapes,
        new(FieldTypes.None, "Info: Læs SOP før kontrol"),
        new(FieldTypes.ShowPdf, "SOP Køleskab"),
        new(FieldTypes.Signature, "Underskrift")
    ];

    /// <summary>The 4c reader on top of the Status fixture's services, as the plugin registers it.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.TryAddTransient<IControlRoundReader>(sp =>
            (BackendConfigurationComplianceReportService)sp
                .GetRequiredService<IBackendConfigurationComplianceReportService>());
        services.TryAddTransient<IControlScopeReader, ControlScopeReader>();
        services.TryAddTransient<IControlReportReader, ControlReportReader>();
    }

    private sealed record Round(int PropertyId, DateTime Day, SeededRound Seeded, ControlTaskLink Link);

    /// <summary>A running control of <paramref name="shapes"/>, module on, and one of its rounds a week or more back.</summary>
    private async Task<Round> PastControlRoundAsync(TemplateFieldSeed[] shapes)
    {
        await UseRecordedAdhocSettingsAsync();
        var propertyId = await SeedPropertyAsync("Slutgården");
        var (day, open) = await SeedControlRoundAsync(propertyId, "Hold Slut", shapes);
        await SwitchOnAsync();
        var past = day;
        while (past >= DateTime.UtcNow.Date.AddDays(-7))
        {
            past = past.AddDays(-7);
        }

        ControlTaskLink link;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            link = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.AreaRulePlanningId == open.TaskId);
        }

        var (complianceId, caseId) = await SeedRoundAsync(link.ItemPlanningId, propertyId, past);
        return new Round(propertyId, past, open with { ComplianceId = complianceId, CaseId = caseId }, link);
    }

    /// <summary>The worker completes the round in the app, as the recorded old app does (every rule fires).</summary>
    private async Task CompleteInAppAsync(Round round)
    {
        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(
            RecordedOldAppCompletion(round.Day, round.Seeded), new AdhocCallContext());
        Assert.That(response.Event.Completed, Is.True, "the completion is never refused");
    }

    private async Task<ControlRoundsModel> StatusRoundsAsync(Round round)
    {
        var rounds = await RequestAsync((IComplianceStatusService x) => x.GetRoundsAsync(round.Link.Id,
            DateTime.UtcNow.Date.AddDays(-60), DateTime.UtcNow.Date.AddDays(60), CancellationToken.None));
        Assert.That(rounds.Success, Is.True, rounds.Message);
        return rounds.Model;
    }

    private async Task<ControlRoundModel> StatusRoundAsync(Round round) =>
        (await StatusRoundsAsync(round)).Rounds.Single(x => x.ComplianceId == round.Seeded.ComplianceId);

    private async Task<List<ControlRuleHit>> HitsOfAsync(int caseId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking().Where(x => x.MicrotingSdkCaseId == caseId && x.FieldRuleId > 0)
            .OrderBy(x => x.Id).ToListAsync();
    }

    private static readonly string[] Checks = ["Temperatur", "Tilstand", "Utæt", "Foto"];

    // ------------------------------------------------------------------ I1

    [Test]
    public async Task NonCheckFields_NotSubControls_NotReportRows()
    {
        var round = await PastControlRoundAsync(ShapesWithNonChecks);
        await CompleteInAppAsync(round);

        Assert.That((await StatusRoundsAsync(round)).SubControls.Select(x => x.Label), Is.EqualTo(Checks),
            "the Status tab's Delkontroller are the checks only");

        int setId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            setId = await db.ControlRollouts.Where(x => x.Id == round.Link.ControlRolloutId)
                .Select(x => x.ControlSetId).SingleAsync();
        }

        Microting.eForm.Infrastructure.Data.Entities.Language danish;
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            danish = await sdk.Languages.AsNoTracking().SingleAsync(x => x.Id == DanishLanguageId);
        }

        var today = DateTime.UtcNow.Date;
        var report = await RequestAsync((IControlReportReader x) => x.ReadAsync(
            new ControlReportScope(setId, null, null, new HashSet<int>()), round.PropertyId, danish,
            today.AddDays(-60), today, today, CancellationToken.None));
        var control = report.Controls.Single(x => x.LinkId == round.Link.Id);
        Assert.That(control.Rounds.Single(x => x.ComplianceId == round.Seeded.ComplianceId).Done, Is.True,
            "arrange: the round is done in the report");
        Assert.That(control.Rows.Select(x => x.Label).Distinct(), Is.EqualTo(Checks),
            "the control report's rows are the checks only, on a done round too");
    }

    // ------------------------------------------------------------------ I2

    [Test]
    public async Task AppRound_FollowUpFailed_PendingOnStatus_RetryMakesIt_ReminderGateOffNotOwed()
    {
        var round = await PastControlRoundAsync(RulesBaselineShapes);
        FollowUpsFail = true;
        await CompleteInAppAsync(round);

        var hits = await HitsOfAsync(round.Seeded.CaseId);
        var followUp = hits.Single(x => x.Action == FieldRuleAction.CreateFollowUp);
        var reminder = hits.Single(x => x.Action == FieldRuleAction.SendReminder);
        Assert.That((followUp.Source, followUp.AdhocTaskId), Is.EqualTo((ControlHitSource.App, (int?)null)),
            "arrange: the app rule's follow-up failed");
        Assert.That(reminder.RemindOn, Is.Null, "arrange: the reminder gate is off, so the reminder waits");
        var status = await StatusRoundAsync(round);
        Assert.That((status.Done, status.RegisteredByOffice, status.FollowUpsPending), Is.EqualTo((true, false, true)),
            "an app round with a rule follow-up owed has the retry");

        // Still failing: the retry answers 200 with 4a's warning, and the button stays.
        var warning = await RequestAsync((Services.BackendConfigurationLocalizationService.IBackendConfigurationLocalizationService x) =>
            Task.FromResult(x.GetString(ComplianceOfficeRegistrationErrors.FollowUpFailed)));
        var failed = await RetryAsync(round);
        Assert.That((failed.FollowUpTaskIds, failed.Warnings), Is.EqualTo((new List<int>(), new List<string> { warning })));
        Assert.That((await StatusRoundAsync(round)).FollowUpsPending, Is.True);

        FollowUpsFail = false;
        var retried = await RetryAsync(round);

        var made = (await HitsOfAsync(round.Seeded.CaseId)).Single(x => x.Id == followUp.Id).AdhocTaskId;
        Assert.That(made, Is.Not.Null, "the retry made the rule's follow-up");
        Assert.That((retried.CaseId, retried.FollowUpTaskIds, retried.Warnings),
            Is.EqualTo((round.Seeded.CaseId, new List<int> { made!.Value }, new List<string>())));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.AdhocTasks.CountAsync(x => x.SourceRef != null
                && x.SourceRef.StartsWith($"ctl:{round.Seeded.ComplianceId}:")), Is.EqualTo(1), "made once");
        }

        var after = await StatusRoundAsync(round);
        Assert.That(after.FollowUpsPending, Is.False,
            "nothing is owed: the reminder recorded while the gate is off waits by design");
        Assert.That(after.Deviations.Single().AdhocTaskId, Is.EqualTo(made));
        Assert.That((await HitsOfAsync(round.Seeded.CaseId)).Single(x => x.Id == reminder.Id).RemindOn, Is.Null,
            "the retry plans no reminder while the gate is off");

        var again = await Assert.ThrowsAsync<ComplianceRequestException>(() => RetryAsync(round));
        Assert.That((again!.StatusCode, again.ErrorKeys),
            Is.EqualTo((409, (IReadOnlyList<string>)[ComplianceOfficeRegistrationErrors.AlreadyDone])),
            "nothing owed: a repeat is 4a's refusal of a done round, as before");
    }

    /// <summary>"Opret opfølgninger igen": the Status tab posts 4a's repeat body.</summary>
    private async Task<OfficeRegistrationResultModel> RetryAsync(Round round)
    {
        var answer = await RequestAsync((IComplianceOfficeRegistrationService x) => x.RegisterAsync(
            round.Seeded.ComplianceId, new OfficeRegistrationModel
            {
                SiteId = 0, DoneDate = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), Answers = []
            }, CancellationToken.None));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }
}
