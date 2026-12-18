#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>
/// A crash between the link and the task (spec section 5) leaves a link with no task id. The next run takes such a
/// link once it is ten minutes old: one orphan task of the template's form is adopted, none is made again, more are
/// reported with their ids and nothing is guessed. A younger link may still be in the making and is left alone.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlOrphanAdopterTests : ComplianceRolloutRerunTestBase
{
    /// <summary>The link loses its task id as a crash before step 5 leaves it, and is made <paramref name="age"/> old.</summary>
    private async Task CrashAsync(int linkId, TimeSpan age)
    {
        var then = DateTime.UtcNow - age;
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = await db.ControlTaskLinks.Where(x => x.Id == linkId).Select(x => x.PropertyId).SingleAsync();
        await db.ControlTaskLinks.Where(x => x.Id == linkId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.AreaRulePlanningId, 0)
            .SetProperty(x => x.ItemPlanningId, 0)
            .SetProperty(x => x.CreatedAt, then)
            .SetProperty(x => x.UpdatedAt, then));
        var arpIds = await db.AreaRulePlannings
            .Where(x => x.PropertyId == property && !db.ControlTaskLinks.Any(l => l.AreaRulePlanningId == x.Id))
            .Select(x => x.Id).ToListAsync();
        // As a real crash leaves it: made a moment after the link, by the create that then crashed.
        await db.AreaRulePlannings.Where(x => arpIds.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, then.AddSeconds(1)));
    }

    [Test]
    public async Task ZeroLink_OneOrphan_Adopted()
    {
        var (property, group) = await PropertyWithGroupAsync("Forældreløs");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var orphan = link.AreaRulePlanningId;
        await CrashAsync(link.Id, TimeSpan.FromMinutes(11));
        // The crash came before the calendar rows were written.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.CalendarConfigurations.Where(x => x.AreaRulePlanningId == orphan).ExecuteDeleteAsync();
            await db.AreaRulePlanningWorkerTags.Where(x => x.AreaRulePlanningId == orphan).ExecuteDeleteAsync();
        }

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var after = await LinkOfAsync(property, water);
        Assert.That(after.AreaRulePlanningId, Is.EqualTo(orphan));
        Assert.That(after.ItemPlanningId, Is.EqualTo((await TaskAsync(orphan)).ItemPlanningId));
        Assert.That((after.LastChange, after.PendingChange), Is.EqualTo((ControlChange.New, (string?)null)));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Is.EqualTo(new[] { orphan }));
        Assert.That(await WorkerTagsOfAsync(orphan), Is.EqualTo(new[] { group }), "the writer ran");
        await using var read = CreateFreshBackendConfigurationDbContext();
        var config = await read.CalendarConfigurations.SingleAsync(x => x.AreaRulePlanningId == orphan);
        Assert.That((config.StartHour, config.Duration), Is.EqualTo((7.5, 2.0)));
    }

    [Test]
    public async Task ZeroLink_OneOrphanWithCalendarRows_AdoptedWithoutTwins()
    {
        var (property, group) = await PropertyWithGroupAsync("Forældreløs hel");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await CrashAsync(link.Id, TimeSpan.FromMinutes(11));

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That(result.New, Is.EqualTo(1), string.Join("; ", result.Messages));
        Assert.That(await WorkerTagsOfAsync(link.AreaRulePlanningId), Is.EqualTo(new[] { group }));
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.CalendarConfigurations.CountAsync(x => x.AreaRulePlanningId == link.AreaRulePlanningId
            && x.WorkflowState != Removed), Is.EqualTo(1));
    }

    [Test]
    public async Task ZeroLink_NoOrphan_Created()
    {
        var (property, group) = await PropertyWithGroupAsync("Ingen forældreløs");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await CrashAsync(link.Id, TimeSpan.FromMinutes(11));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            // The crash came before the wizard wrote anything.
            await db.AreaRulePlannings.Where(x => x.Id == link.AreaRulePlanningId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var after = await LinkOfAsync(property, water);
        Assert.That(after.Id, Is.EqualTo(link.Id), "made on the same link");
        Assert.That(after.AreaRulePlanningId, Is.Not.Zero.And.Not.EqualTo(link.AreaRulePlanningId));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)),
            Is.EqualTo(new[] { after.AreaRulePlanningId }));
        Assert.That(await WorkerTagsOfAsync(after.AreaRulePlanningId), Is.EqualTo(new[] { group }));
        Assert.That(after.LastChange, Is.EqualTo(ControlChange.New));
    }

    [Test]
    public async Task ZeroLink_TwoOrphans_FailedWithIds_NothingGuessed()
    {
        var (property, group) = await PropertyWithGroupAsync("To forældreløse");
        var tank1 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1");
        var tank2 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 2");
        var slurry = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var rolloutId = await RolledOutAsync(property, group, (slurry, ControlAppliesTo.EachOutdoor));
        var first = await LinkOfAsync(property, slurry, tank1);
        var second = await LinkOfAsync(property, slurry, tank2);
        await CrashAsync(first.Id, TimeSpan.FromMinutes(11));
        await CrashAsync(second.Id, TimeSpan.FromMinutes(11));
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");
        var ids = string.Join(", ", new[] { first.AreaRulePlanningId, second.AreaRulePlanningId }.Order());

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((0, 2)));
        Assert.That(result.Messages, Has.All.Contains($"Flere mulige opgaver: {ids}"));
        foreach (var key in new[] { tank1, tank2 })
        {
            var after = await LinkOfAsync(property, slurry, key);
            Assert.That(after.AreaRulePlanningId, Is.Zero, "nothing guessed");
            Assert.That(after.PendingChange, Is.EqualTo($"Flere mulige opgaver: {ids}"));
            Assert.That(after.LastChange, Is.EqualTo(ControlChange.New), "LastChange stays");
        }

        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore), "nothing created");
        Assert.That(await RunCountAsync(rolloutId, x => x.Failed), Is.EqualTo(2));
    }

    [Test]
    public async Task ZeroLink_YoungerThanTenMinutes_LeftAlone()
    {
        var (property, group) = await PropertyWithGroupAsync("Ung");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await CrashAsync(link.Id, TimeSpan.FromMinutes(2));
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Unchanged, result.Failed), Is.EqualTo((0, 1, 0)));
        Assert.That((await LinkOfAsync(property, water)).AreaRulePlanningId, Is.Zero);
        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore));
    }

    [Test]
    public async Task ZeroLink_OrphanHasNewerForm_WrittenFormIsTheOrphans()
    {
        var (property, group) = await PropertyWithGroupAsync("Nyere skema");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var form = await CheckListOfAsync(water);
        var older = await CheckListOfAsync(await WeeklyTemplateAsync("Ældre skema"));
        await CrashAsync(link.Id, TimeSpan.FromMinutes(11));
        // The crash came after the wizard made the task with the template's form, before the link said so.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WrittenCheckListId, older));
        }

        Assert.That((await RunAgainAsync(rolloutId, property)).New, Is.EqualTo(1));

        var after = await LinkOfAsync(property, water);
        Assert.That((after.AreaRulePlanningId, after.WrittenCheckListId), Is.EqualTo((link.AreaRulePlanningId, form)));
        Assert.That((await RunAgainAsync(rolloutId, property)).Unchanged, Is.EqualTo(1), "no form change to apply");
    }

    [Test]
    public async Task LeftOutZeroLink_Young_LeftAlone()
    {
        var (property, group) = await PropertyWithGroupAsync("Ung udeladt");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await CrashAsync(feedLink.Id, TimeSpan.FromMinutes(2));
        await RemoveFromSetAsync(rolloutId, water);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((0, 0)), "possibly still being made");
        var after = await LinkOfAsync(property, feed);
        Assert.That((after.WorkflowState, after.AreaRulePlanningId), Is.EqualTo((Constants.WorkflowStates.Created, 0)));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)),
            Is.EqualTo(new[] { feedLink.AreaRulePlanningId }));
    }

    [Test]
    public async Task LeftOutZeroLink_Due_OneOrphan_OrphanDeletedWithTheLink()
    {
        var (property, group) = await PropertyWithGroupAsync("Gammel udeladt");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await CrashAsync(feedLink.Id, TimeSpan.FromMinutes(11));
        await RemoveFromSetAsync(rolloutId, water);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That((await LinkOfAsync(property, feed)).WorkflowState, Is.EqualTo(Removed));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)), Is.Empty,
            "the crash's task is not stranded without a link");
    }

    [Test]
    public async Task LeftOutZeroLink_OrphanMadeWithinTenMinutesOfTheLink_Deleted()
    {
        var (property, group) = await PropertyWithGroupAsync("Inden for vinduet");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await CrashAsync(feedLink.Id, TimeSpan.FromMinutes(30));
        await MoveTaskCreatedAtAsync(feedLink.AreaRulePlanningId, feedLink.Id, TimeSpan.FromMinutes(9));
        await RemoveFromSetAsync(rolloutId, water);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That((await LinkOfAsync(property, feed)).WorkflowState, Is.EqualTo(Removed));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)), Is.Empty);
    }

    [Test]
    public async Task LeftOutZeroLink_SameFormTaskMadeLater_NeverDeleted_LinkKeptAndFailed()
    {
        var (property, group) = await PropertyWithGroupAsync("Uden for vinduet");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await CrashAsync(feedLink.Id, TimeSpan.FromMinutes(30));
        // The only matching task was made 20 minutes after the link: by hand, not by the crashed create.
        await MoveTaskCreatedAtAsync(feedLink.AreaRulePlanningId, feedLink.Id, TimeSpan.FromMinutes(20));
        await RemoveFromSetAsync(rolloutId, water);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((0, 1)), string.Join("; ", result.Messages));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)),
            Is.EqualTo(new[] { feedLink.AreaRulePlanningId }), "a task a person may have made is never deleted");
        var after = await LinkOfAsync(property, feed);
        Assert.That((after.WorkflowState, after.AreaRulePlanningId), Is.EqualTo((Constants.WorkflowStates.Created, 0)));
        Assert.That(after.PendingChange, Does.Contain(feedLink.AreaRulePlanningId.ToString()));
        Assert.That(result.Messages.Single(), Does.StartWith("Fodersystem: ").And.Contain(after.PendingChange));
    }

    [Test]
    public async Task ZeroLink_OrphanMadeWithinTenMinutesOfTheLink_Adopted()
    {
        var (property, group) = await PropertyWithGroupAsync("Overtag i vinduet");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await CrashAsync(link.Id, TimeSpan.FromMinutes(30));
        await MoveTaskCreatedAtAsync(link.AreaRulePlanningId, link.Id, TimeSpan.FromMinutes(9));

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That((await LinkOfAsync(property, water)).AreaRulePlanningId, Is.EqualTo(link.AreaRulePlanningId));
    }

    [Test]
    public async Task ZeroLink_SameFormTaskMadeLater_NotAdopted_Untouched_AlsoWhenLeftOut()
    {
        var (property, group) = await PropertyWithGroupAsync("Overtag ikke");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        var handMade = feedLink.AreaRulePlanningId;
        await CrashAsync(feedLink.Id, TimeSpan.FromMinutes(30));
        // The only matching task was made 20 minutes after the link: by hand, not by the crashed create.
        await MoveTaskCreatedAtAsync(handMade, feedLink.Id, TimeSpan.FromMinutes(20));
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Unchanged, result.Failed), Is.EqualTo((0, 1, 1)), string.Join("; ", result.Messages));
        var after = await LinkOfAsync(property, feed);
        Assert.That(after.AreaRulePlanningId, Is.Zero, "not adopted");
        Assert.That(after.PendingChange, Does.Contain("kan være oprettet i hånden").And.Contain(handMade.ToString()));
        Assert.That(result.Messages.Single(), Does.StartWith("Fodersystem: "));
        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore), "nothing created either");
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)), Is.EqualTo(new[] { handMade }));

        await RemoveFromSetAsync(rolloutId, water);
        var leftOut = await RunAgainAsync(rolloutId, property);

        Assert.That((leftOut.LeftOut, leftOut.Failed), Is.EqualTo((0, 1)), string.Join("; ", leftOut.Messages));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(feed)), Is.EqualTo(new[] { handMade }),
            "the customer's task is never deleted");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.AnyAsync(x => x.AreaRulePlanningId == handMade), Is.False,
            "and never owned by a link");
    }

    /// <summary>The task is made <paramref name="after"/> the link was.</summary>
    private async Task MoveTaskCreatedAtAsync(int areaRulePlanningId, int linkId, TimeSpan after)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var linkCreated = await db.ControlTaskLinks.Where(x => x.Id == linkId).Select(x => x.CreatedAt).SingleAsync();
        await db.AreaRulePlannings.Where(x => x.Id == areaRulePlanningId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, linkCreated + after));
    }

    /// <summary>The rollout's set keeps only <paramref name="keptTemplateId"/>.</summary>
    private async Task RemoveFromSetAsync(int rolloutId, int keptTemplateId)
    {
        var setId = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.ControlSetId;
        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
        [
            new Infrastructure.Models.ComplianceControlSets.ControlSetTemplateModel
                { ControlTemplateId = keptTemplateId, AppliesTo = ControlAppliesTo.Property }
        ]))).Success);
    }
}
