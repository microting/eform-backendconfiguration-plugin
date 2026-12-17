/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.EventDeployService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NSubstitute;

/// <summary>
/// <see cref="BackendConfigurationTaskWizardService.RepairEformMismatch"/> heals a task whose
/// <c>Planning.RelatedEFormId</c> (what the items-planning scheduler creates new cases from) or
/// open cases were left on an older eForm than <c>AreaRule.EformId</c> (what the wizard, task
/// list and Compliance rows show). Before #1114 editing a task's eForm left the Planning behind,
/// and the existing repair pass only runs when the eForm is CHANGED, so those tasks never healed.
///
/// Runs the REAL wizard service and the REAL <see cref="EventDeployService"/> against a real
/// <c>eFormCore.Core</c>, so the re-pointing is asserted on the rows themselves.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class TaskWizardEformMismatchRepairTests : TestBaseSetup
{
    private const string CommentTemplateXml = @"
<?xml version='1.0' encoding='UTF-8'?>
<Main>
    <Id>9060</Id>
    <Repeated>0</Repeated>
    <Label>CommentMain</Label>
    <StartDate>2017-07-07</StartDate>
    <EndDate>2027-07-07</EndDate>
    <Language>da</Language>
    <MultiApproval>false</MultiApproval>
    <FastNavigation>false</FastNavigation>
    <Review>false</Review>
    <Summary>false</Summary>
    <DisplayOrder>0</DisplayOrder>
    <ElementList>
        <Element type='DataElement'>
            <Id>9060</Id>
            <Label>CommentDataElement</Label>
            <Description><![CDATA[CommentDataElementDescription]]></Description>
            <DisplayOrder>0</DisplayOrder>
            <ReviewEnabled>false</ReviewEnabled>
            <ManualSync>false</ManualSync>
            <ExtraFieldsEnabled>false</ExtraFieldsEnabled>
            <DoneButtonDisabled>false</DoneButtonDisabled>
            <ApprovalEnabled>false</ApprovalEnabled>
            <DataItemList>
                <DataItem type='Comment'>
                    <Id>73660</Id>
                    <Label>CommentField</Label>
                    <Description><![CDATA[CommentFieldDescription]]></Description>
                    <DisplayOrder>0</DisplayOrder>
                    <Multi>1</Multi>
                    <GeolocationEnabled>false</GeolocationEnabled>
                    <Split>false</Split>
                    <Value />
                    <ReadOnly>false</ReadOnly>
                    <Mandatory>false</Mandatory>
                    <Color>e8eaf6</Color>
                </DataItem>
            </DataItemList>
        </Element>
    </ElementList>
</Main>";

    /// <summary>SDK <c>Case.Status</c> of a live, unanswered case.</summary>
    private const int OpenCaseStatus = 33;

    /// <summary>SDK <c>Case.Status</c> of an answered case.</summary>
    private const int CompletedStatus = 100;

    private const int OpenPlanningStatus = 66;

    private sealed class Scenario
    {
        public BackendConfigurationTaskWizardService Service = null!;
        public IEventDeployService EventDeployService = null!;
        public AreaRulePlanning Arp = null!;
        public Property Property = null!;
        public Area Area = null!;
        public Planning Planning = null!;
        public Site Site = null!;
        public int OldTemplateId;
        public int NewTemplateId;
    }

    /// <summary>
    /// A task whose AreaRule is on the NEW eForm while its Planning is on the OLD eForm
    /// (the new one when <paramref name="planningOnNewEform"/>), with one assigned site.
    /// </summary>
    private async Task<Scenario> SeedAsync(string tag, int microtingUid, bool active = true,
        bool planningOnNewEform = false, bool substituteEventDeploy = false)
    {
        var core = await GetCore();
        var language = await MicrotingDbContext!.Languages.FirstAsync();

        var oldTemplateId = await core.TemplateCreate(await core.TemplateFromXml(CommentTemplateXml));
        var newTemplateId = await core.TemplateCreate(await core.TemplateFromXml(CommentTemplateXml));

        var area = new Area
        {
            Type = AreaTypesEnum.Type1, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var property = new Property
        {
            Name = $"EformMismatch-{tag}-{Guid.NewGuid()}", ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRule = new AreaRule
        {
            AreaId = area.Id, PropertyId = property.Id, EformId = newTemplateId, EformName = "CommentMain",
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var startDate = DateTime.UtcNow.Date.AddDays(-60);
        var planning = new Planning
        {
            Enabled = active, RepeatEvery = 1, RepeatType = RepeatType.Month, StartDate = startDate,
            RelatedEFormId = planningOnNewEform ? newTemplateId : oldTemplateId,
            RelatedEFormName = "stale",
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var arp = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = property.Id, AreaId = area.Id,
            ItemPlanningId = planning.Id, StartDate = startDate, Status = active,
            RepeatType = 3, RepeatEvery = 1,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(arp);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var site = new Site
        {
            Name = $"eform-mismatch-{tag}", MicrotingUid = microtingUid, LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext.Sites.AddAsync(site);
        await MicrotingDbContext.SaveChangesAsync();

        await BackendConfigurationPnDbContext.PlanningSites.AddAsync(
            new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite
            {
                AreaRulePlanningsId = arp.Id, SiteId = site.Id,
                WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
            });
        await BackendConfigurationPnDbContext.PropertyWorkers.AddAsync(new PropertyWorker
        {
            PropertyId = property.Id, WorkerId = site.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        await ItemsPlanningPnDbContext.PlanningSites.AddAsync(
            new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite
            {
                PlanningId = planning.Id, SiteId = site.Id,
                WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
            });
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        userService.GetCurrentUserLanguage().Returns(Task.FromResult(language));
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));

        IEventDeployService eventDeployService;
        if (substituteEventDeploy)
        {
            eventDeployService = Substitute.For<IEventDeployService>();
        }
        else
        {
            var services = new ServiceCollection();
            services.AddSingleton(Substitute.For<IBackendConfigurationCalendarService>());
            eventDeployService = new EventDeployService(
                BackendConfigurationPnDbContext, ItemsPlanningPnDbContext, coreHelper,
                services.BuildServiceProvider(), TestContextLogger<EventDeployService>.Instance);
        }

        var service = new BackendConfigurationTaskWizardService(
            new BackendConfigurationLocalizationService(),
            userService,
            BackendConfigurationPnDbContext,
            coreHelper,
            ItemsPlanningPnDbContext,
            eventDeployService,
            new CalendarOccurrenceRetractionService(
                BackendConfigurationPnDbContext, ItemsPlanningPnDbContext, coreHelper,
                TestContextLogger<CalendarOccurrenceRetractionService>.Instance),
            TestContextLogger<BackendConfigurationTaskWizardService>.Instance);

        return new Scenario
        {
            Service = service, EventDeployService = eventDeployService, Arp = arp, Property = property,
            Area = area, Planning = planning, Site = site,
            OldTemplateId = oldTemplateId, NewTemplateId = newTemplateId
        };
    }

    /// <summary>
    /// One occurrence on <paramref name="eformId"/>: SDK case + PlanningCase + PlanningCaseSite +
    /// Compliance. <paramref name="retired"/> mirrors what the items-planning rotation does once the
    /// deadline passes (case Removed, PlanningCase/PlanningCaseSite Retracted, Compliance left live
    /// as the overdue entry) - the shape the production tenant's wrong-form cases have.
    /// </summary>
    private async Task<(Case SdkCase, Compliance Compliance)> SeedOccurrenceAsync(
        Scenario s, int eformId, DateTime deadline, int caseStatus, DateTime? doneAt = null, bool retired = false)
    {
        var sdkCase = new Case
        {
            SiteId = s.Site.Id, CheckListId = eformId, Status = caseStatus, DoneAt = doneAt,
            WorkflowState = retired ? Constants.WorkflowStates.Removed : Constants.WorkflowStates.Created
        };
        await MicrotingDbContext!.Cases.AddAsync(sdkCase);
        await MicrotingDbContext.SaveChangesAsync();

        var planningCase = new PlanningCase
        {
            PlanningId = s.Planning.Id, Status = OpenPlanningStatus, MicrotingSdkeFormId = eformId,
            WorkflowState = retired ? Constants.WorkflowStates.Retracted : Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningCases.AddAsync(planningCase);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        await ItemsPlanningPnDbContext.PlanningCaseSites.AddAsync(new PlanningCaseSite
        {
            PlanningId = s.Planning.Id, PlanningCaseId = planningCase.Id,
            MicrotingSdkSiteId = s.Site.Id, MicrotingSdkeFormId = eformId,
            MicrotingSdkCaseId = sdkCase.Id, Status = OpenPlanningStatus,
            WorkflowState = retired ? Constants.WorkflowStates.Retracted : Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var compliance = new Compliance
        {
            PlanningId = s.Planning.Id, PropertyId = s.Property.Id, AreaId = s.Area.Id,
            Deadline = deadline.Date, StartDate = deadline.Date.AddDays(-30),
            MicrotingSdkCaseId = sdkCase.Id, MicrotingSdkeFormId = eformId,
            PlanningCaseSiteId = planningCase.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Compliances.AddAsync(compliance);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        return (sdkCase, compliance);
    }

    private async Task<Planning> ReadPlanningAsync(Scenario s) =>
        await ItemsPlanningPnDbContext!.Plannings.AsNoTracking().FirstAsync(x => x.Id == s.Planning.Id);

    private async Task<Case> ReadCaseAsync(int id) =>
        await MicrotingDbContext!.Cases.AsNoTracking().FirstAsync(x => x.Id == id);

    private async Task<Compliance> ReadComplianceAsync(int id) =>
        await BackendConfigurationPnDbContext!.Compliances.AsNoTracking().FirstAsync(x => x.Id == id);

    [Test]
    public async Task RepairEformMismatch_PlanningOnTheOldEform_IsSetToTheTaskEform()
    {
        var s = await SeedAsync("planning-old", 8101);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(planning.RelatedEFormId, Is.EqualTo(s.NewTemplateId),
                "the scheduler must create the next cases on the eForm the task shows");
            Assert.That(planning.RelatedEFormName, Is.EqualTo("CommentMain"));
        });
    }

    [Test]
    public async Task RepairEformMismatch_OpenUnansweredOverdueCaseOnTheOldChecklist_IsRepointedToTheTaskEform()
    {
        // The Planning is already right; only the overdue case is still on the old checklist,
        // so the old id has to be found from the case itself.
        var s = await SeedAsync("overdue-open", 8102, planningOnNewEform: true);
        var (sdkCase, compliance) = await SeedOccurrenceAsync(
            s, s.OldTemplateId, DateTime.UtcNow.Date.AddDays(-10), OpenCaseStatus, retired: true);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var reloadedCase = await ReadCaseAsync(sdkCase.Id);
        var reloadedCompliance = await ReadComplianceAsync(compliance.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(result.Message, Is.EqualTo("EformMismatchRepaired"));
            Assert.That(reloadedCase.CheckListId, Is.EqualTo(s.NewTemplateId),
                "the compliance fill dialog renders the case's CheckListId");
            Assert.That(reloadedCompliance.MicrotingSdkCaseId, Is.EqualTo(sdkCase.Id));
            Assert.That(reloadedCompliance.MicrotingSdkeFormId, Is.EqualTo(s.NewTemplateId));
        });
    }

    [Test]
    public async Task RepairEformMismatch_PlanningAndOverdueCaseOnTheOldEform_BothMoveToTheTaskEform()
    {
        var s = await SeedAsync("both-old", 8103);
        var (sdkCase, compliance) = await SeedOccurrenceAsync(
            s, s.OldTemplateId, DateTime.UtcNow.Date.AddDays(-10), OpenCaseStatus, retired: true);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        var reloadedCase = await ReadCaseAsync(sdkCase.Id);
        var reloadedCompliance = await ReadComplianceAsync(compliance.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(planning.RelatedEFormId, Is.EqualTo(s.NewTemplateId));
            Assert.That(reloadedCase.CheckListId, Is.EqualTo(s.NewTemplateId));
            Assert.That(reloadedCompliance.MicrotingSdkeFormId, Is.EqualTo(s.NewTemplateId));
        });
    }

    [Test]
    public async Task RepairEformMismatch_CompletedCase_StaysOnItsEform()
    {
        var s = await SeedAsync("completed", 8104);
        var (doneCase, compliance) = await SeedOccurrenceAsync(
            s, s.OldTemplateId, DateTime.UtcNow.Date.AddDays(-10), CompletedStatus,
            doneAt: DateTime.UtcNow.AddDays(-11));

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        var reloadedCase = await ReadCaseAsync(doneCase.Id);
        var reloadedCompliance = await ReadComplianceAsync(compliance.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(planning.RelatedEFormId, Is.EqualTo(s.NewTemplateId));
            Assert.That(reloadedCase.CheckListId, Is.EqualTo(s.OldTemplateId),
                "a completed case is the record of what was filled in");
            Assert.That(reloadedCase.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(reloadedCompliance.MicrotingSdkCaseId, Is.EqualTo(doneCase.Id));
            Assert.That(reloadedCompliance.MicrotingSdkeFormId, Is.EqualTo(s.OldTemplateId));
        });
    }

    [Test]
    public async Task RepairEformMismatch_PartiallyAnsweredOverdueCase_StaysOnItsEform()
    {
        var s = await SeedAsync("answered", 8105, planningOnNewEform: true);
        var (sdkCase, compliance) = await SeedOccurrenceAsync(
            s, s.OldTemplateId, DateTime.UtcNow.Date.AddDays(-10), OpenCaseStatus, retired: true);
        await MicrotingDbContext!.FieldValues.AddAsync(new FieldValue
        {
            CaseId = sdkCase.Id, CheckListId = sdkCase.CheckListId, Value = "an answer",
            WorkflowState = Constants.WorkflowStates.Created
        });
        await MicrotingDbContext.SaveChangesAsync();

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var reloadedCase = await ReadCaseAsync(sdkCase.Id);
        var reloadedCompliance = await ReadComplianceAsync(compliance.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(reloadedCase.CheckListId, Is.EqualTo(s.OldTemplateId),
                "an answer entered on the old template stays on it");
            Assert.That(reloadedCompliance.MicrotingSdkeFormId, Is.EqualTo(s.OldTemplateId));
        });
    }

    [Test]
    public async Task RepairEformMismatch_InactiveTask_SyncsThePlanningButRepairsNoCase()
    {
        var s = await SeedAsync("inactive", 8106, active: false, substituteEventDeploy: true);
        var (sdkCase, _) = await SeedOccurrenceAsync(
            s, s.OldTemplateId, DateTime.UtcNow.Date.AddDays(-10), OpenCaseStatus, retired: true);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        var reloadedCase = await ReadCaseAsync(sdkCase.Id);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(planning.RelatedEFormId, Is.EqualTo(s.NewTemplateId),
                "activating the task later must deploy the eForm the task shows");
            Assert.That(reloadedCase.CheckListId, Is.EqualTo(s.OldTemplateId));
        });
        await s.EventDeployService.DidNotReceiveWithAnyArgs().RepairEformForOpenOccurrencesAsync(
            default!, default, default, default);
    }

    [Test]
    public async Task RepairEformMismatch_NoMismatch_IsANoOp()
    {
        var s = await SeedAsync("no-mismatch", 8107, planningOnNewEform: true, substituteEventDeploy: true);
        var (sdkCase, _) = await SeedOccurrenceAsync(
            s, s.NewTemplateId, DateTime.UtcNow.Date.AddDays(5), OpenCaseStatus);
        var planningBefore = await ReadPlanningAsync(s);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(result.Message, Is.EqualTo("EformMismatchNothingToRepair"));
            Assert.That(planning.RelatedEFormName, Is.EqualTo(planningBefore.RelatedEFormName),
                "nothing differed, so nothing is written");
            Assert.That(planning.UpdatedAt, Is.EqualTo(planningBefore.UpdatedAt));
        });
        await s.EventDeployService.DidNotReceiveWithAnyArgs().RepairEformForOpenOccurrencesAsync(
            default!, default, default, default);
        Assert.That((await ReadCaseAsync(sdkCase.Id)).CheckListId, Is.EqualTo(s.NewTemplateId));
    }

    [Test]
    public async Task RepairEformMismatch_TaskEformIsRemoved_IsRefusedAndChangesNothing()
    {
        var s = await SeedAsync("target-removed", 8108);
        await MicrotingDbContext!.CheckLists
            .Where(x => x.Id == s.NewTemplateId)
            .ExecuteUpdateAsync(x => x.SetProperty(c => c.WorkflowState, Constants.WorkflowStates.Removed));

        var result = await s.Service.RepairEformMismatch(s.Arp.Id);

        var planning = await ReadPlanningAsync(s);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo("EformMismatchTaskEformUnusable"));
            Assert.That(planning.RelatedEFormId, Is.EqualTo(s.OldTemplateId));
        });
    }

    [Test]
    public async Task RepairEformMismatch_UnknownTask_IsRefused()
    {
        var s = await SeedAsync("unknown", 8109);

        var result = await s.Service.RepairEformMismatch(s.Arp.Id + 10_000);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo("TaskNotFound"));
        });
    }
}
