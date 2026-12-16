/*
The MIT License (MIT)

Copyright (c) 2007 - 2023 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

namespace BackendConfiguration.Pn.Integration.Test;

using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using Services.BackendConfigurationCompliancesService;
using Services.BackendConfigurationLocalizationService;
using Services.BackendConfigurationStatsService;
using BackendConfiguration.Pn.Infrastructure.Models.Compliances.Index;
using Microting.eFormApi.BasePn.Abstractions;
using NSubstitute;
using eFormCore;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class BackendConfigurationCompliancesServiceStatsTest : TestBaseSetup
{
    // Opted out of the fixture-scoped schema replay: assertions are global
    // aggregates. Also every test seeds its own "Miljøtilsyn" PlanningTag, and
    // Stats() picks one via .Where(x => x.Name == "Miljøtilsyn").FirstAsync()
    // (BackendConfigurationCompliancesService.cs:615) - filtered by name but not
    // scoped per test, so accumulated tags would make later tests read the first.
    protected override bool ResetDatabasePerTest => true;

    [Test]
    public async Task Stats_WithNoData_ReturnsZeroValues()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();
        var connectionString = MicrotingDbContext!.Database.GetConnectionString();

        // Create required planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(connectionString!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        Assert.That(result.Model.TotalCount, Is.EqualTo(0));
        Assert.That(result.Model.TodayCount, Is.EqualTo(0));
        Assert.That(result.Model.OneWeekInTheFutureCount, Is.EqualTo(0));
        Assert.That(result.Model.OneWeekCount, Is.EqualTo(0));
        Assert.That(result.Model.TwoWeeksCount, Is.EqualTo(0));
        Assert.That(result.Model.OneMonthCount, Is.EqualTo(0));
        Assert.That(result.Model.TwoMonthsCount, Is.EqualTo(0));
        Assert.That(result.Model.ThreeMonthsCount, Is.EqualTo(0));
        Assert.That(result.Model.SixMonthsCount, Is.EqualTo(0));
        Assert.That(result.Model.MoreThanSixMonthsCount, Is.EqualTo(0));
    }

    [Test]
    public async Task Stats_WithMultipleCompliances_CountsCorrectly()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn" required by Stats method
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Create compliances with different deadlines
        var random = new Random();
        var now = DateTime.UtcNow;

        // 1 compliance one week in the future
        await CreateCompliance(now.AddDays(5));

        // 2 compliances today or past
        await CreateCompliance(now);
        await CreateCompliance(now.AddDays(-1));

        // 1 compliance one week ago
        await CreateCompliance(now.AddDays(-5));

        // 1 compliance two weeks ago
        await CreateCompliance(now.AddDays(-10));

        // 1 compliance one month ago
        await CreateCompliance(now.AddDays(-20));

        // 1 compliance two months ago
        await CreateCompliance(now.AddDays(-45));

        // 1 compliance three months ago
        await CreateCompliance(now.AddDays(-75));

        // 1 compliance six months ago
        await CreateCompliance(now.AddDays(-120));

        // 1 compliance more than six months ago
        await CreateCompliance(now.AddDays(-200));

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        Assert.That(result.Model.TotalCount, Is.EqualTo(10));
        Assert.That(result.Model.OneWeekInTheFutureCount, Is.EqualTo(1));
        Assert.That(result.Model.TodayCount, Is.GreaterThanOrEqualTo(2)); // Today and past
        Assert.That(result.Model.OneWeekCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.TwoWeeksCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.OneMonthCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.TwoMonthsCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.ThreeMonthsCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.SixMonthsCount, Is.GreaterThanOrEqualTo(1));
        Assert.That(result.Model.MoreThanSixMonthsCount, Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public async Task Stats_WithEnvironmentInspectionTaggedCompliances_CountsCorrectly()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Create planning with all required fields
        var planning = new Planning
        {
            WorkflowState = Constants.WorkflowStates.Created,
            Enabled = true,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
            RepeatEvery = 1,
            RepeatType = RepeatType.Day,
            RelatedEFormId = 0
        };
        await ItemsPlanningPnDbContext.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Associate planning with environment inspection tag
        var planningTag = new PlanningsTags
        {
            PlanningId = planning.Id,
            PlanningTagId = envTag.Id,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext.PlanningsTags.AddAsync(planningTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var property = new Property
        {
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext!.SaveChangesAsync();

        var area = new Area
        {
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };

        await BackendConfigurationPnDbContext.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRule = new AreaRule
        {
            AreaId = area.Id,
            WorkflowState = Constants.WorkflowStates.Created,
            PropertyId = property.Id,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRulePlanning = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id,
            ItemPlanningId = planning.Id,
            ItemPlanningTagId = envTag.Id,
            PropertyId = property.Id,
            Status = true,
            // #1325: a task whose missed occurrences are reported
            ComplianceEnabled = true,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(areaRulePlanning);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRulePlanningTag = new AreaRulePlanningTag
        {
            AreaRulePlanningId = areaRulePlanning.Id,
            ItemPlanningTagId = envTag.Id,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };

        await BackendConfigurationPnDbContext.AreaRulePlanningTags.AddAsync(areaRulePlanningTag);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;

        // Create 3 compliances with environment tag - 2 today/past, 1 in future
        // Ensure planning.Id is valid before creating compliances
        Assert.That(planning.Id, Is.GreaterThan(0), "Planning ID should be greater than 0");
        Assert.That(envTag.Id, Is.GreaterThan(0), "EnvTag ID should be greater than 0");

        await CreateCompliance(now.AddDays(-2), planning.Id, envTag.Id);
        await CreateCompliance(now.AddDays(-10), planning.Id, envTag.Id); // Oldest
        await CreateCompliance(now.AddDays(5), planning.Id, envTag.Id);

        // Create 2 compliances without environment tag
        await CreateCompliance(now.AddDays(-1));
        await CreateCompliance(now.AddDays(3));

        // Clear change tracker to ensure fresh data from database
        ItemsPlanningPnDbContext.ChangeTracker.Clear();
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();

        // Diagnostic: Verify the data was created correctly
        var createdCompliances = await BackendConfigurationPnDbContext.Compliances.ToListAsync();
        var createdPlanningsTags = await ItemsPlanningPnDbContext.PlanningsTags.ToListAsync();
        var createdPlannings = await ItemsPlanningPnDbContext.Plannings.ToListAsync();
        var createdPlanningTags = await ItemsPlanningPnDbContext.PlanningTags.ToListAsync();

        Assert.That(createdCompliances.Count, Is.EqualTo(5), "Should have 5 compliances");
        Assert.That(createdPlanningsTags.Count, Is.EqualTo(1), "Should have 1 PlanningsTags entry");
        Assert.That(createdPlannings.Count, Is.EqualTo(1), "Should have 1 Planning");
        Assert.That(createdPlanningTags.Count, Is.EqualTo(1), "Should have 1 PlanningTag");
        Assert.That(createdPlanningTags[0].Name, Is.EqualTo("Miljøtilsyn"),
            $"PlanningTag name should be 'Miljøtilsyn', but was '{createdPlanningTags[0].Name}'");
        Assert.That(createdCompliances.Count(c => c.PlanningId == planning.Id), Is.EqualTo(3),
            $"Should have 3 compliances with PlanningId={planning.Id}");
        Assert.That(createdPlanningsTags[0].PlanningId, Is.EqualTo(planning.Id),
            $"PlanningsTags.PlanningId should match planning.Id");
        Assert.That(createdPlanningsTags[0].PlanningTagId, Is.EqualTo(envTag.Id),
            $"PlanningsTags.PlanningTagId should match envTag.Id");

        // Verify the Stats method can find the tag
        var foundTag = await ItemsPlanningPnDbContext.PlanningTags.Where(x => x.Name == "Miljøtilsyn").FirstOrDefaultAsync();
        Assert.That(foundTag, Is.Not.Null, "Stats method should be able to find the 'Miljøtilsyn' tag");
        Assert.That(foundTag.Id, Is.EqualTo(envTag.Id), "Found tag ID should match envTag.Id");

        // Test the exact query logic that Stats uses
        var testComplianceList = BackendConfigurationPnDbContext.Compliances;
        var testFiltered = testComplianceList.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed).ToList();
        Assert.That(testFiltered.Count, Is.EqualTo(5), $"Should have 5 non-removed compliances, found {testFiltered.Count}");

        var testMatchingCompliances = testFiltered.Where(x =>
        {
            var planningTags = ItemsPlanningPnDbContext.PlanningsTags
                .Where(y => y.PlanningId == x.PlanningId && y.PlanningTagId == foundTag.Id)
                .ToList();
            return planningTags.Any();
        }).ToList();

        Assert.That(testMatchingCompliances.Count, Is.EqualTo(3),
            $"Test query should find 3 matching compliances. Found {testMatchingCompliances.Count}. " +
            $"Compliances with PlanningId: {string.Join(", ", testFiltered.Select(c => $"Id={c.Id},PlanningId={c.PlanningId}"))}");

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        Assert.That(result.Model.TotalCount, Is.EqualTo(5));
        Assert.That(result.Model.NumberOfPlannedEnvironmentInspectionTagTasks, Is.EqualTo(1));
        Assert.That(result.Model.TodayCountEnvironmentInspectionTag, Is.EqualTo(2));
        Assert.That(result.Model.DateOfOldestEnvironmentInspectionTagPlannedTask, Is.Not.Null);
        // The oldest should be 10 days ago
        var expectedOldest = now.AddDays(-10).Date;
        Assert.That(result.Model.DateOfOldestEnvironmentInspectionTagPlannedTask!.Value.Date,
            Is.EqualTo(expectedOldest));
    }

    [Test]
    public async Task Stats_WithWorkorderCases_CountsCorrectly()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;

        // Create workorder cases
        await CreateWorkorderCase(CaseStatusesEnum.Ongoing, true, now.AddDays(-5));
        await CreateWorkorderCase(CaseStatusesEnum.Awaiting, true, now.AddDays(-10)); // Oldest non-completed
        await CreateWorkorderCase(CaseStatusesEnum.Completed, true, now.AddDays(-3)); // Counted in total, excluded from oldest

        // Create workorder cases that shouldn't be counted at all:
        await CreateWorkorderCase(CaseStatusesEnum.NewTask, true, now.AddDays(-7)); // NewTask - excluded from both
        await CreateWorkorderCase(CaseStatusesEnum.Ongoing, false, now.AddDays(-8)); // Not leading case - excluded from both

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        // NumberOfAdHocTasks counts all except NewTask: Ongoing, Awaiting, Completed = 3
        Assert.That(result.Model.NumberOfAdHocTasks, Is.EqualTo(3));
        Assert.That(result.Model.DateOfOldestAdHocTask, Is.Not.Null);
        // DateOfOldestAdHocTask excludes Completed and NewTask, so oldest is the Awaiting from 10 days ago
        var expectedOldest = now.AddDays(-10).Date;
        Assert.That(result.Model.DateOfOldestAdHocTask!.Value.Date, Is.EqualTo(expectedOldest));
    }

    [Test]
    public async Task Stats_WithAreaRulePlannings_CountsCorrectly()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Create area rule plannings with different boolean status values
        // The Stats method counts distinct Status values (true/false)
        await CreateAreaRulePlanning(true);  // Status = true
        await CreateAreaRulePlanning(true);  // Status = true (duplicate)
        await CreateAreaRulePlanning(false); // Status = false
        await CreateAreaRulePlanning(true);  // Status = true (duplicate)

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        // Should count 2 distinct status values: true and false
        Assert.That(result.Model.NumberOfPlannedTasks, Is.EqualTo(2));
    }

    [Test]
    public async Task Stats_WithCompletedEnvironmentInspectionPlannings_CountsLast30Days()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Create planning with all required fields
        var planning = new Planning
        {
            WorkflowState = Constants.WorkflowStates.Created,
            Enabled = true,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
            RepeatEvery = 1,
            RepeatType = RepeatType.Day,
            RelatedEFormId = 0
        };
        await ItemsPlanningPnDbContext.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Associate planning with environment inspection tag
        var planningTag = new PlanningsTags
        {
            PlanningId = planning.Id,
            PlanningTagId = envTag.Id,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext.PlanningsTags.AddAsync(planningTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;

        // Create completed planning cases - 2 within last 30 days, 1 older
        await CreatePlanningCase(planning.Id, 100, now.AddDays(-10));
        await CreatePlanningCase(planning.Id, 100, now.AddDays(-25));
        await CreatePlanningCase(planning.Id, 100, now.AddDays(-40)); // Too old

        // Create incomplete planning case (shouldn't count)
        await CreatePlanningCase(planning.Id, 50, now.AddDays(-5));

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);
        Assert.That(result.Model.NumberOfCompletedEnvironmentInspectionTagPlanningsLast30Days, Is.EqualTo(2));
    }

    [Test]
    public async Task Stats_WithRandomData_ReturnsConsistentResults()
    {
        // Arrange
        var core = await GetCore();
        var localizationService = new BackendConfigurationLocalizationService();
        var userService = Substitute.For<IUserService>();

        // Create planning tag "Miljøtilsyn"
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        var random = new Random(12345); // Fixed seed for reproducibility
        var now = DateTime.UtcNow;

        // Generate random compliances
        var complianceCount = random.Next(5, 15);
        for (int i = 0; i < complianceCount; i++)
        {
            var daysOffset = random.Next(-365, 30);
            await CreateCompliance(now.AddDays(daysOffset));
        }

        // Generate random workorder cases
        var workorderCount = random.Next(3, 8);
        for (int i = 0; i < workorderCount; i++)
        {
            var status = random.Next(0, 2) == 0 ? CaseStatusesEnum.Ongoing : CaseStatusesEnum.Awaiting;
            await CreateWorkorderCase(status, true, now.AddDays(-random.Next(1, 60)));
        }

        var compliancesService = new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext,
            BackendConfigurationPnDbContext!,
            userService,
            localizationService,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!
        );

        // Act
        var result = await compliancesService.Stats();

        // Assert - Verify basic consistency
        Assert.That(result, Is.Not.Null);
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model, Is.Not.Null);

        // Total count should match what we created
        var actualComplianceCount = await BackendConfigurationPnDbContext!.Compliances.CountAsync();
        Assert.That(result.Model.TotalCount, Is.EqualTo(actualComplianceCount));

        // Ad hoc tasks should match active workorder cases
        var actualWorkorderCount = await BackendConfigurationPnDbContext.WorkorderCases
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.CaseStatusesEnum != CaseStatusesEnum.NewTask)
            .Where(x => x.LeadingCase == true)
            .CountAsync();
        Assert.That(result.Model.NumberOfAdHocTasks, Is.EqualTo(actualWorkorderCount));
    }

    // ------------------------------------------------------------------
    // #1325 — a task with ComplianceEnabled = false ("Overskredet opgave vises ikke i
    // app") hides its missed occurrences from Index, ComplianceStatus and Stats.
    // ------------------------------------------------------------------

    [Test]
    public async Task Index_ComplianceDisabledTask_HidesYesterdaysMissedRow_ListsTodaysRow()
    {
        await GetCore();
        var today = DateTime.UtcNow.Date;
        var (propertyId, hiddenComplianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: false, today.AddDays(-1));
        var (_, todayComplianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: false, today, propertyId);

        var result = await BuildCompliancesService().Index(new CompliancesRequestModel { PropertyId = propertyId });

        Assert.That(result.Success, Is.True, result.Message);
        var ids = result.Model.Entities.Select(x => x.Id).ToList();
        Assert.That(ids, Does.Not.Contain(hiddenComplianceId),
            "a missed occurrence of a ComplianceEnabled=false task must not be listed");
        Assert.That(ids, Is.EqualTo(new[] { todayComplianceId }),
            "today's occurrence is not missed yet and must still be listed");
    }

    /// <summary>
    /// #1382 — the compliance list shows a calendar occurrence on its own date; a legacy row
    /// (no CalendarConfiguration) keeps the Deadline − 1 day display. Both carry the stored
    /// Deadline for the #1300 future-task guard.
    /// </summary>
    [TestCase(true, 0)]
    [TestCase(false, -1)]
    public async Task Index_Deadline_IsTheOccurrenceDateForACalendarTask_DeadlineMinusOneForLegacy(
        bool calendarTask, int expectedOffsetDays)
    {
        await GetCore();
        var today = DateTime.UtcNow.Date;
        var (propertyId, complianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: true, today);
        var planningId = await BackendConfigurationPnDbContext!.Compliances
            .Where(x => x.Id == complianceId).Select(x => x.PlanningId).SingleAsync();
        var arpId = await BackendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.ItemPlanningId == planningId).Select(x => x.Id).SingleAsync();
        // CalendarConfigurations is in no seed file, so the per-test reset keeps its rows
        // while AreaRulePlannings restarts its ids: an earlier test's row would make this
        // ARP a calendar task.
        await BackendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => x.AreaRulePlanningId == arpId)
            .ExecuteDeleteAsync();
        if (calendarTask)
        {
            await BackendConfigurationPnDbContext.CalendarConfigurations.AddAsync(new CalendarConfiguration
            {
                AreaRulePlanningId = arpId, StartHour = 9.0, Duration = 1.0,
                WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
            });
            await BackendConfigurationPnDbContext.SaveChangesAsync();
        }

        var result = await BuildCompliancesService().Index(new CompliancesRequestModel { PropertyId = propertyId });

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model.Entities.Single(x => x.Id == complianceId);
        Assert.Multiple(() =>
        {
            Assert.That(row.Deadline, Is.EqualTo(today.AddDays(expectedOffsetDays)));
            Assert.That(row.ComplianceDeadline, Is.EqualTo(today));
        });
    }

    [Test]
    public async Task ComplianceStatus_OnlyOpenRowIsHiddenOverdue_ReturnsZero_ComplianceEnabledTwinReturnsOne()
    {
        await GetCore();
        var yesterday = DateTime.UtcNow.Date.AddDays(-1);
        var (hiddenPropertyId, _) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: false, yesterday);
        var (reportedPropertyId, _) =
            await SeedTaskWithCompliance("Property B", complianceEnabled: true, yesterday);

        var service = BuildCompliancesService();
        var hidden = await service.ComplianceStatus(hiddenPropertyId);
        var reported = await service.ComplianceStatus(reportedPropertyId);

        Assert.That(hidden.Success, Is.True, hidden.Message);
        Assert.That(hidden.Model, Is.EqualTo(0),
            "a property whose only open row is a hidden missed occurrence has nothing overdue");
        Assert.That(reported.Success, Is.True, reported.Message);
        Assert.That(reported.Model, Is.EqualTo(1),
            "the ComplianceEnabled=true twin's missed occurrence is still reported");
    }

    [Test]
    public async Task Stats_HiddenOverdueRow_IsNotCountedInPastBuckets_ComplianceEnabledTwinIs()
    {
        await GetCore();
        var envTag = new PlanningTag
        {
            Name = "Miljøtilsyn",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(envTag);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        // Both three days ago: inside TodayCount (<= today) and OneWeekCount (last 7 days).
        var threeDaysAgo = DateTime.UtcNow.AddDays(-3);
        await SeedTaskWithCompliance("Property A", complianceEnabled: false, threeDaysAgo);
        await SeedTaskWithCompliance("Property B", complianceEnabled: true, threeDaysAgo);

        var result = await BuildCompliancesService().Stats();

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.TotalCount, Is.EqualTo(1),
            "only the ComplianceEnabled=true twin's missed occurrence counts");
        Assert.That(result.Model.TodayCount, Is.EqualTo(1));
        Assert.That(result.Model.OneWeekCount, Is.EqualTo(1));
    }

    // ------------------------------------------------------------------
    // #1325 — the dashboard's BackendConfigurationStatsService.GetPlannedTaskDays. Its
    // Exceeded bucket is the legacy clock check `Deadline.AddDays(-1) < today`, which
    // counts a row dated TODAY as exceeded. A ComplianceEnabled=false task is never
    // overdue, so its open rows up to and including today are not counted
    // (HiddenOverdueRule.ExcludeNeverOverdue). Each task sits on its own property and
    // is read through the propertyIds filter, so the two halves cannot see each other.
    // ------------------------------------------------------------------

    [TestCase(0)]  // dated today: the legacy check already calls it exceeded
    [TestCase(-1)] // dated yesterday: a missed occurrence
    public async Task GetPlannedTaskDays_DisabledTaskOpenRow_IsNotExceeded_EnabledTwinIs(int deadlineOffsetDays)
    {
        await GetCore();
        var deadline = DateTime.UtcNow.Date.AddDays(deadlineOffsetDays);
        var (hiddenPropertyId, _) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: false, deadline);
        var (reportedPropertyId, _) =
            await SeedTaskWithCompliance("Property B", complianceEnabled: true, deadline);

        var service = BuildStatsService();
        var hidden = await service.GetPlannedTaskDays([hiddenPropertyId], [], []);
        var reported = await service.GetPlannedTaskDays([reportedPropertyId], [], []);

        Assert.That(hidden.Success, Is.True, hidden.Message);
        Assert.That(reported.Success, Is.True, reported.Message);
        Assert.Multiple(() =>
        {
            Assert.That(hidden.Model.Exceeded, Is.EqualTo(0),
                "an open row of a ComplianceEnabled=false task is never exceeded");
            Assert.That(reported.Model.Exceeded, Is.EqualTo(1),
                "the ComplianceEnabled=true twin keeps the legacy Deadline.AddDays(-1) < today check");
        });
    }

    /// <summary>
    /// #1325 boundary: ExcludeNeverOverdue stops at today. A disabled task's row dated
    /// TOMORROW is not overdue under any rule and still lands in the Today bucket
    /// (<c>Deadline.AddDays(-1) == today</c>), exactly as for an enabled task.
    /// </summary>
    [Test]
    public async Task GetPlannedTaskDays_DisabledTaskRowDatedTomorrow_IsStillCountedInToday()
    {
        await GetCore();
        var (propertyId, _) = await SeedTaskWithCompliance(
            "Property A", complianceEnabled: false, DateTime.UtcNow.Date.AddDays(1));

        var result = await BuildStatsService().GetPlannedTaskDays([propertyId], [], []);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Exceeded, Is.EqualTo(0));
            Assert.That(result.Model.Today, Is.EqualTo(1),
                "only rows up to and including today are excluded; tomorrow's row is still planned work");
        });
    }

    // ------------------------------------------------------------------
    // #1413 — duplicate live translations for one (planning|area, language) made Index
    // throw "Sequence contains more than one element" (an empty HTTP 500). The lowest-Id
    // live translation is the one shown.
    // ------------------------------------------------------------------

    [Test]
    public async Task Index_DuplicatePlanningNameTranslations_Succeeds_ShowsLowerIdName()
    {
        await GetCore();
        var (propertyId, complianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: true, DateTime.UtcNow.Date);
        var planningId = await PlanningIdOf(complianceId);
        await AddPlanningNameTranslation(planningId, "Task A duplicate");

        var result = await BuildCompliancesService().Index(new CompliancesRequestModel { PropertyId = propertyId });

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model.Entities.Single(x => x.Id == complianceId);
        Assert.That(row.ItemName, Is.EqualTo("Task A"),
            "the lower-Id live translation is the one shown");
    }

    [Test]
    public async Task Index_DuplicateAreaTranslations_Succeeds_ShowsLowerIdName()
    {
        await GetCore();
        var (propertyId, complianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: true, DateTime.UtcNow.Date);
        var areaId = await BackendConfigurationPnDbContext!.Compliances
            .Where(x => x.Id == complianceId).Select(x => x.AreaId).SingleAsync();
        await BackendConfigurationPnDbContext.AreaTranslations.AddAsync(new AreaTranslation
        {
            AreaId = areaId,
            LanguageId = 1,
            Name = "Area A duplicate",
            Description = "",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var result = await BuildCompliancesService().Index(new CompliancesRequestModel { PropertyId = propertyId });

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model.Entities.Single(x => x.Id == complianceId);
        Assert.That(row.ControlArea, Is.EqualTo("Area A"),
            "the lower-Id live translation is the one shown");
    }

    [Test]
    public async Task Index_RemovedAndLivePlanningNameTranslation_ShowsTheLiveOne()
    {
        await GetCore();
        var (propertyId, complianceId) =
            await SeedTaskWithCompliance("Property A", complianceEnabled: true, DateTime.UtcNow.Date);
        var planningId = await PlanningIdOf(complianceId);
        // The seeded (lower-Id) translation is removed; a newer live one replaces it.
        await ItemsPlanningPnDbContext!.PlanningNameTranslation
            .Where(x => x.PlanningId == planningId)
            .ExecuteUpdateAsync(x => x.SetProperty(t => t.WorkflowState, Constants.WorkflowStates.Removed));
        await AddPlanningNameTranslation(planningId, "Task A renamed");

        var result = await BuildCompliancesService().Index(new CompliancesRequestModel { PropertyId = propertyId });

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model.Entities.Single(x => x.Id == complianceId);
        Assert.That(row.ItemName, Is.EqualTo("Task A renamed"),
            "a removed translation is never shown while a live one exists");
    }

    private Task<int> PlanningIdOf(int complianceId)
        => BackendConfigurationPnDbContext!.Compliances
            .Where(x => x.Id == complianceId).Select(x => x.PlanningId).SingleAsync();

    private async Task AddPlanningNameTranslation(int planningId, string name)
    {
        await ItemsPlanningPnDbContext!.PlanningNameTranslation.AddAsync(new PlanningNameTranslation
        {
            PlanningId = planningId,
            LanguageId = 1,
            Name = name,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();
    }

    private BackendConfigurationStatsService BuildStatsService()
        => new(
            BackendConfigurationPnDbContext!,
            TestContextLogger<BackendConfigurationStatsService>.Instance,
            new BackendConfigurationLocalizationService(),
            ItemsPlanningPnDbContext!,
            CaseTemplatePnDbContext!,
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!));

    private BackendConfigurationCompliancesService BuildCompliancesService()
    {
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        userService.GetCurrentUserLanguage().Returns(Task.FromResult(
            new Microting.eForm.Infrastructure.Data.Entities.Language
                { Id = 1, Name = "English", LanguageCode = "en-US" }));

        return new BackendConfigurationCompliancesService(
            ItemsPlanningPnDbContext!,
            BackendConfigurationPnDbContext!,
            userService,
            new BackendConfigurationLocalizationService(),
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!),
            TimePlanningPnDbContext!);
    }

    /// <summary>
    /// Seeds one task (Area + AreaTranslation, AreaRule, Planning + PlanningNameTranslation,
    /// AreaRulePlanning with the given <paramref name="complianceEnabled"/>) and one live,
    /// uncompleted Compliance on <paramref name="deadline"/>. The translations in language 1
    /// are what Index needs to list the row. Reuses <paramref name="propertyId"/> when given.
    /// </summary>
    private async Task<(int PropertyId, int ComplianceId)> SeedTaskWithCompliance(
        string propertyName, bool complianceEnabled, DateTime deadline, int? propertyId = null)
    {
        if (propertyId == null)
        {
            var property = new Property
            {
                Name = $"{propertyName}-{Guid.NewGuid()}",
                ItemPlanningTagId = 0,
                WorkflowState = Constants.WorkflowStates.Created,
                CreatedByUserId = 1,
                UpdatedByUserId = 1
            };
            await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
            await BackendConfigurationPnDbContext.SaveChangesAsync();
            propertyId = property.Id;
        }

        var area = new Area
        {
            Type = AreaTypesEnum.Type1,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        await BackendConfigurationPnDbContext.AreaTranslations.AddAsync(new AreaTranslation
        {
            AreaId = area.Id,
            LanguageId = 1,
            Name = "Area A",
            Description = "",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var areaRule = new AreaRule
        {
            AreaId = area.Id,
            PropertyId = propertyId.Value,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var planning = new Planning
        {
            Enabled = true,
            RepeatEvery = 1,
            RepeatType = RepeatType.Day,
            RelatedEFormId = 0,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        await ItemsPlanningPnDbContext.PlanningNameTranslation.AddAsync(new PlanningNameTranslation
        {
            PlanningId = planning.Id,
            LanguageId = 1,
            Name = "Task A",
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();

        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id,
            AreaId = area.Id,
            PropertyId = propertyId.Value,
            ItemPlanningId = planning.Id,
            Status = true,
            ComplianceEnabled = complianceEnabled,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var compliance = new Compliance
        {
            Deadline = deadline,
            PlanningId = planning.Id,
            PropertyId = propertyId.Value,
            AreaId = area.Id,
            StartDate = deadline.AddDays(-7),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.Compliances.AddAsync(compliance);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        return (propertyId.Value, compliance.Id);
    }

    // Helper methods
    private async Task CreateCompliance(DateTime deadline, int? planningId = null, int? itemPlanningTagId = null)
    {
        // Create Property for this compliance with the appropriate ItemPlanningTagId
        var property = new Property
        {
            Name = Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
            ItemPlanningTagId = itemPlanningTagId ?? 0
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        var compliance = new Compliance
        {
            Deadline = deadline,
            PlanningId = planningId ?? 0,
            PropertyId = property.Id,
            StartDate = deadline.AddDays(-7),
            WorkflowState = Constants.WorkflowStates.Created,
            AreaId = 1
        };

        await BackendConfigurationPnDbContext.Compliances.AddAsync(compliance);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    // ---- Adhoc tasks next to the legacy ones (Adhoc M6 phase 4) ----

    /// <summary>The per-test database reset does not cover the Adhoc tables or this flag: leave none behind.</summary>
    [TearDown]
    public async Task CleanAdhocTasks()
    {
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!,
            Services.BackendConfigurationAdhocService.Access.AdhocSettings.LegacyMigratedName, null);
    }

    /// <summary>The service over an empty Adhoc table, with the "Miljøtilsyn" tag Stats() needs and the migrated flag.</summary>
    private async Task<BackendConfigurationCompliancesService> AdhocStatsSutAsync(bool migrated)
    {
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!,
            Services.BackendConfigurationAdhocService.Access.AdhocSettings.LegacyMigratedName, migrated ? "true" : null);
        await ItemsPlanningPnDbContext!.PlanningTags.AddAsync(new PlanningTag
        {
            Name = "Miljøtilsyn", WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();
        return new BackendConfigurationCompliancesService(ItemsPlanningPnDbContext, BackendConfigurationPnDbContext!,
            Substitute.For<IUserService>(), new BackendConfigurationLocalizationService(),
            new EFormCoreService(MicrotingDbContext!.Database.GetConnectionString()!), TimePlanningPnDbContext!);
    }

    private async Task CreateAdhocTask(AdhocTaskStatus status, DateTime createdAt)
    {
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        var task = new AdhocTaskEntity
        {
            Title = "Skift filter", Description = "", PropertyId = property.Id, Status = status,
            CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await task.Create(BackendConfigurationPnDbContext!);
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == task.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(t => t.CreatedAt, createdAt));
    }

    private async Task CreateEveryAdhocStatus(DateTime now)
    {
        await CreateAdhocTask(AdhocTaskStatus.New, now.AddDays(-4));
        await CreateAdhocTask(AdhocTaskStatus.InProgress, now.AddDays(-6));
        await CreateAdhocTask(AdhocTaskStatus.Done, now.AddDays(-40));
        await CreateAdhocTask(AdhocTaskStatus.ToDistribute, now.AddDays(-50));
        await CreateAdhocTask(AdhocTaskStatus.Archived, now.AddDays(-60));
    }

    [Test]
    public async Task NumberOfAdHocTasks_CountsBoth_UntilMigrated()
    {
        var now = DateTime.UtcNow;
        var sut = await AdhocStatsSutAsync(migrated: false);
        await CreateWorkorderCase(CaseStatusesEnum.Ongoing, true, now.AddDays(-5));
        await CreateWorkorderCase(CaseStatusesEnum.Completed, true, now.AddDays(-3));
        await CreateEveryAdhocStatus(now);

        var result = await sut.Stats();

        // 2 legacy + Adhoc New, InProgress, Done (ToDistribute and Archived do not count).
        Assert.That(result.Model.NumberOfAdHocTasks, Is.EqualTo(5));
    }

    [Test]
    public async Task NumberOfAdHocTasks_AdhocOnly_WhenMigrated()
    {
        var now = DateTime.UtcNow;
        var sut = await AdhocStatsSutAsync(migrated: true);
        await CreateWorkorderCase(CaseStatusesEnum.Ongoing, true, now.AddDays(-5));
        await CreateEveryAdhocStatus(now);

        var result = await sut.Stats();

        Assert.That(result.Model.NumberOfAdHocTasks, Is.EqualTo(3));
        Assert.That(result.Model.DateOfOldestAdHocTask!.Value.Date, Is.EqualTo(now.AddDays(-6).Date),
            "the oldest open Adhoc task (Done and ToDistribute are not open)");
    }

    [Test]
    public async Task DateOfOldestAdHocTask_TakesTheOlderSource()
    {
        var now = DateTime.UtcNow;
        var sut = await AdhocStatsSutAsync(migrated: false);
        await CreateWorkorderCase(CaseStatusesEnum.Ongoing, true, now.AddDays(-5));
        await CreateEveryAdhocStatus(now);

        Assert.That((await sut.Stats()).Model.DateOfOldestAdHocTask!.Value.Date, Is.EqualTo(now.AddDays(-6).Date));

        await CreateWorkorderCase(CaseStatusesEnum.Awaiting, true, now.AddDays(-9));

        Assert.That((await sut.Stats()).Model.DateOfOldestAdHocTask!.Value.Date, Is.EqualTo(now.AddDays(-9).Date));
    }

    private async Task CreateWorkorderCase(CaseStatusesEnum status, bool leadingCase, DateTime createdAt, int? itemPlanningTagId = null)
    {
        // Create Property first (required by PropertyWorker)
        var property = new Property
        {
            Name = Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
            ItemPlanningTagId = itemPlanningTagId ?? 0
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create PropertyWorker (required by WorkorderCase)
        var propertyWorker = new PropertyWorker
        {
            PropertyId = property.Id,
            WorkerId = 1,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext.PropertyWorkers.AddAsync(propertyWorker);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create WorkorderCase
        var workorderCase = new WorkorderCase
        {
            PropertyWorkerId = propertyWorker.Id,
            CaseStatusesEnum = status,
            LeadingCase = leadingCase,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedAt = createdAt,
            CaseId = 0,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        };

        await BackendConfigurationPnDbContext.WorkorderCases.AddAsync(workorderCase);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private async Task CreateAreaRulePlanning(bool status, int? itemPlanningTagId = null)
    {
        // Create Property first (required by AreaRule)
        var property = new Property
        {
            Name = Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
            ItemPlanningTagId = 0  // AreaRulePlannings don't need environment tag association on Property
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create Area
        var area = new Area
        {
            WorkflowState = Constants.WorkflowStates.Created
        };
        await BackendConfigurationPnDbContext.Areas.AddAsync(area);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create AreaRule that references both Property and Area
        var areaRule = new AreaRule
        {
            AreaId = area.Id,
            WorkflowState = Constants.WorkflowStates.Created,
            PropertyId = property.Id
        };
        await BackendConfigurationPnDbContext.AreaRules.AddAsync(areaRule);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create AreaRulePlanning that references the AreaRule
        var areaRulePlanning = new AreaRulePlanning
        {
            AreaId = area.Id,
            AreaRuleId = areaRule.Id,
            ItemPlanningId = 1,
            Status = status,
            WorkflowState = Constants.WorkflowStates.Created
        };

        await BackendConfigurationPnDbContext.AreaRulePlannings.AddAsync(areaRulePlanning);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        // Create AreaRulePlanningTag if itemPlanningTagId is provided
        if (itemPlanningTagId.HasValue)
        {
            var areaRulePlanningTag = new AreaRulePlanningTag
            {
                AreaRulePlanningId = areaRulePlanning.Id,
                ItemPlanningTagId = itemPlanningTagId.Value,
                WorkflowState = Constants.WorkflowStates.Created,
                CreatedByUserId = 1,
                UpdatedByUserId = 1
            };

            await BackendConfigurationPnDbContext.AreaRulePlanningTags.AddAsync(areaRulePlanningTag);
            await BackendConfigurationPnDbContext.SaveChangesAsync();
        }
    }

    private async Task CreatePlanningCase(int planningId, int status, DateTime updatedAt)
    {
        var planningCase = new PlanningCase
        {
            PlanningId = planningId,
            Status = status,
            WorkflowState = Constants.WorkflowStates.Created,
            MicrotingSdkCaseDoneAt = updatedAt
        };

        await ItemsPlanningPnDbContext!.PlanningCases.AddAsync(planningCase);
        await ItemsPlanningPnDbContext.SaveChangesAsync();
    }
}
