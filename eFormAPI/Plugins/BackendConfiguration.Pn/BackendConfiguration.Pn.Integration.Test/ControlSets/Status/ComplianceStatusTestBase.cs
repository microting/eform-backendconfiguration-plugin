#nullable enable
// The folder is Status/, the namespace is part 3's: NewTableGuard exempts exactly that namespace, and the fixtures
// of part 4 read ControlTaskLinks.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.EventDeployService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The tenant of the part 4 fixtures (Status and office registration): <see cref="ComplianceRolloutTestBase"/>
/// (switch on, rollouts as the plugin registers them) plus a running control and its rounds. A round is deployed as
/// the calendar deploys one (<see cref="FieldFrequencyTestBase.DeployRoundAsync"/>), and a done round is completed
/// as <c>BackendConfigurationCompliancesService.Update</c> leaves it: the Compliance row soft-deleted, the SDK case,
/// its PlanningCaseSite and PlanningCase at status 100 with the done time and the worker.
/// </summary>
public abstract class ComplianceStatusTestBase : ComplianceRolloutTestBase
{
    /// <summary>The Status service (p4s3), as the plugin registers it.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IComplianceStatusService>(ComplianceStatusService.Create);
    }

    /// <summary>
    /// A control of <paramref name="templateId"/> on the property, made by a rollout run of a set of its own for
    /// <paramref name="workerTagId"/>, then started on the Planlægning tab (the task's own start date). With a place
    /// the template applies to each place of that place's kind and the control is the one of that place.
    /// </summary>
    protected async Task<(int LinkId, int ItemPlanningId, int AreaRulePlanningId)> SeedRunningControlAsync(
        int propertyId, int templateId, int workerTagId, int? placeId = null)
    {
        var appliesTo = ControlAppliesTo.Property;
        if (placeId is { } place)
        {
            await using var places = CreateFreshBackendConfigurationDbContext();
            var kind = await places.PropertyLocations.Where(x => x.Id == place).Select(x => x.Kind).SingleAsync();
            appliesTo = kind switch
            {
                PropertyLocationKind.Stable => ControlAppliesTo.EachStable,
                PropertyLocationKind.Room => ControlAppliesTo.EachRoom,
                PropertyLocationKind.Outdoor => ControlAppliesTo.EachOutdoor,
                _ => throw new ArgumentOutOfRangeException(nameof(placeId), kind, "no template applies to this kind")
            };
        }

        var setId = await SetWithAsync($"Sæt {Guid.NewGuid():N}", (templateId, appliesTo));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, workerTagId, propertyId));
        var run = await StartRunAsync(rolloutId);
        var ran = await RunPropertyAsync(rolloutId, run.RunId, propertyId);
        Assert.That(ran.Success, Is.True, ran.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.AsNoTracking()
            .SingleAsync(x => x.ControlRolloutId == rolloutId && x.PropertyId == propertyId
                              && x.ControlTemplateId == templateId && x.LocationKey == (placeId ?? 0)
                              && x.Part == ControlTaskPart.Main
                              && x.WorkflowState != Constants.WorkflowStates.Removed);

        var started = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(
            new ControlPlanningActionModel { Action = ControlPlanningAction.Start, LinkIds = [link.Id] }));
        Assert.That(started.Success, Is.True, started.Message);
        Assert.That(started.Model.Single().Success, Is.True, started.Model.Single().Message);
        return (link.Id, link.ItemPlanningId, link.AreaRulePlanningId);
    }

    /// <summary>
    /// One round of the planning's task on the property: its Compliance row, SDK case and PlanningCaseSite, deployed
    /// for <paramref name="siteId"/> (default the tenant's worker). When <paramref name="done"/> the worker completed
    /// it at <paramref name="doneAt"/> (default the deadline at 10:00).
    /// </summary>
    protected async Task<(int ComplianceId, int CaseId)> SeedRoundAsync(int itemPlanningId, int propertyId,
        DateTime deadline, bool done = false, DateTime? doneAt = null, int? siteId = null)
    {
        var site = siteId ?? SiteId;
        deadline = DateTime.SpecifyKind(deadline, DateTimeKind.Utc);
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            var task = await bc.AreaRulePlannings.Include(x => x.AreaRule)
                .SingleAsync(x => x.ItemPlanningId == itemPlanningId && x.PropertyId == propertyId
                                  && x.WorkflowState != Constants.WorkflowStates.Removed);
            var deployed = await RequestAsync((IEventDeployService x) =>
                x.EnsureComplianceForOccurrenceAsync(task, deadline, site));
            Assert.That(deployed?.Created, Is.True, $"no round was deployed on {deadline:yyyy-MM-dd}");
            var round = deployed!;
            if (!done) return (round.ComplianceId, round.SdkCaseId);

            var when = DateTime.SpecifyKind(doneAt ?? deadline.AddHours(10), DateTimeKind.Utc);
            var compliance = await bc.Compliances.SingleAsync(x => x.Id == round.ComplianceId);
            await compliance.Delete(bc);
            await CompleteCaseAsync(round.SdkCaseId, site, when);
            return (round.ComplianceId, round.SdkCaseId);
        }
    }

    /// <summary>The SDK case, its PlanningCaseSite and its PlanningCase marked done, as the compliance update does.</summary>
    private async Task CompleteCaseAsync(int caseId, int siteId, DateTime doneAt)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.SingleAsync(x => x.Id == caseId);
        sdkCase.DoneAt = doneAt;
        sdkCase.DoneAtUserModifiable = doneAt;
        sdkCase.SiteId = siteId;
        sdkCase.Status = 100;
        sdkCase.WorkflowState = Constants.WorkflowStates.Created;
        await sdkCase.Update(sdk);
        var siteName = await sdk.Sites.Where(x => x.Id == siteId).Select(x => x.Name).SingleAsync();

        await using var ip = CreateFreshItemsPlanningDbContext();
        var planningCaseSite = await ip.PlanningCaseSites.SingleAsync(x => x.MicrotingSdkCaseId == caseId
            && x.WorkflowState != Constants.WorkflowStates.Removed);
        planningCaseSite.Status = 100;
        planningCaseSite.MicrotingSdkCaseDoneAt = doneAt;
        planningCaseSite.DoneByUserId = siteId;
        planningCaseSite.DoneByUserName = siteName;
        await planningCaseSite.Update(ip);

        var planningCase = await ip.PlanningCases.SingleAsync(x => x.Id == planningCaseSite.PlanningCaseId);
        if (planningCase.Status == 100) return;
        planningCase.Status = 100;
        planningCase.MicrotingSdkCaseDoneAt = doneAt;
        planningCase.MicrotingSdkCaseId = caseId;
        planningCase.DoneByUserId = siteId;
        planningCase.DoneByUserName = siteName;
        planningCase.WorkflowState = Constants.WorkflowStates.Processed;
        await planningCase.Update(ip);
    }

    /// <summary>
    /// Takes the module switch back to "never set": its row is deleted, as a tenant that never had the module has
    /// none (ControlSetsServiceTestBase writes it on in every SetUp).
    /// </summary>
    protected async Task NeverSwitchedOnAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.PluginConfigurationValues.Where(x => x.Name == ComplianceModuleSwitch.SettingName)
            .ExecuteDeleteAsync();
        Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False);
    }
}
