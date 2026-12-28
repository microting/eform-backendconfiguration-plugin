#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Net;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Choosing the sets a property's shared calendar shows (p5s3, spec sections 2 and 7): no rows means all sets, a
/// saved choice limits the entries and drops the cached public answers, a deleted chosen set drops out (none left: nothing shown), a saved choice never widens to unchosen sets, a
/// set chosen again revives its row (the unique index allows one row per pair), and a set without a control on the
/// property is refused. Module on; today "Wed w4".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarSetsTests : SharedCalendarTestBase
{
    private const string FirstControl = "Aaa kontrol";
    private const string SecondControl = "Bbb kontrol";

    private readonly IUserService _admin = Substitute.For<IUserService>();
    private int _firstSet;
    private int _secondSet;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton(_admin);
        SharedCalendarRegistrations.Add(services);
    }

    [SetUp]
    public async Task AnAdminAndTwoControlsInTwoSets()
    {
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        _admin.ClearReceivedCalls();
        _admin.UserId.Returns(7);
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(danish));
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var first = await SeedRunningControlAsync(PropertyId,
            await TemplateAsync(FirstControl, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)), group);
        var second = await SeedRunningControlAsync(PropertyId,
            await TemplateAsync(SecondControl, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)), group);
        _firstSet = await SetOfAsync(first.LinkId);
        _secondSet = await SetOfAsync(second.LinkId);
    }

    private async Task<int> SetOfAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.Where(x => x.Id == linkId)
            .Join(db.ControlRollouts, l => l.ControlRolloutId, r => r.Id, (_, r) => r.ControlSetId).SingleAsync();
    }

    private DateOnly From => DateOnly.FromDateTime(Day(1, DayOfWeek.Monday));

    private DateOnly To => DateOnly.FromDateTime(Day(6, DayOfWeek.Sunday));

    private Task<SharedCalendarModel> ReadAsync() =>
        RequestAsync((SharedCalendarReader x) => x.ReadAsync(PropertyId, From, To, DanishLanguageId,
            CancellationToken.None));

    private Task<OperationDataResult<List<int>>> SaveAsync(
        params int[] setIds) =>
        RequestAsync((SharedCalendarService x) => x.SaveSetsAsync(PropertyId,
            new SharedCalendarSetsModel { ControlSetIds = setIds.ToList() }, CancellationToken.None));

    private async Task<List<SharedCalendarSet>> RowsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.SharedCalendarSets.AsNoTracking().Where(x => x.PropertyId == PropertyId)
            .OrderBy(x => x.Id).ToListAsync();
    }

    private static string[] Controls(SharedCalendarModel model) =>
        model.Entries.Select(x => x.Control).Distinct().Order().ToArray();

    [Test]
    public async Task NoRows_AllSetsShown()
    {
        var calendar = await ReadAsync();
        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));

        Assert.That(calendar.Sets, Has.Count.EqualTo(2));
        Assert.That(Controls(calendar), Is.EqualTo(new[] { FirstControl, SecondControl }));
        Assert.That(list.Model.Single(x => x.PropertyId == PropertyId).ShownSetIds,
            Is.EquivalentTo(new[] { _firstSet, _secondSet }));
    }

    [Test]
    public async Task SavedChoice_LimitsEntries_AndEvictsTheCache()
    {
        var cache = await RequestAsync((SharedCalendarCache x) => Task.FromResult(x));
        var reads = 0;
        Task<SharedCalendarModel> Cached() => cache.GetOrReadAsync(PropertyId, DanishLanguageId, From, To, async () =>
        {
            reads++;
            return await ReadAsync();
        });
        var before = await Cached();
        await Cached();
        Assert.That(reads, Is.EqualTo(1), "the second answer is served from the cache");
        Assert.That(Controls(before), Is.EqualTo(new[] { FirstControl, SecondControl }));

        var saved = await SaveAsync(_secondSet);

        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.That(saved.Model, Is.EqualTo(new[] { _secondSet }));
        var after = await Cached();
        Assert.That(reads, Is.EqualTo(2), "saving dropped the cached answer");
        Assert.That(Controls(after), Is.EqualTo(new[] { SecondControl }));
        Assert.That(after.Sets, Has.Count.EqualTo(1));
        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));
        var row = list.Model.Single(x => x.PropertyId == PropertyId);
        Assert.That(row.ShownSetIds, Is.EqualTo(new[] { _secondSet }));
        Assert.That(row.Sets, Has.Count.EqualTo(2), "the row still offers both sets");
    }

    [Test]
    public async Task ChosenSetDeleted_DropsOut()
    {
        await SaveAsync(_firstSet, _secondSet);
        await RemoveSetAsync(_firstSet);
        Assert.That(Controls(await ReadAsync()), Is.EqualTo(new[] { SecondControl }), "a removed set drops out");
    }

    [Test]
    public async Task OnlyChosenSetDeleted_NoneLeft_NothingShown()
    {
        await SaveAsync(_firstSet);
        Assert.That(Controls(await ReadAsync()), Is.EqualTo(new[] { FirstControl }));
        await RemoveSetAsync(_firstSet);

        var calendar = await ReadAsync();

        Assert.That(Controls(calendar), Is.Empty,
            "the only chosen set is gone: the calendar fails closed, it never widens to every set");
    }

    [Test]
    public async Task OnlyChosenSetDeletedThroughTheService_CachedAnswerDropped_NothingShown()
    {
        await SaveAsync(_firstSet);
        var cache = await RequestAsync((SharedCalendarCache x) => Task.FromResult(x));
        var reads = 0;
        Task<SharedCalendarModel> Cached() => cache.GetOrReadAsync(PropertyId, DanishLanguageId, From, To, async () =>
        {
            reads++;
            return await ReadAsync();
        });
        Assert.That(Controls(await Cached()), Is.EqualTo(new[] { FirstControl }));

        var deleted = await RequestAsync((IComplianceControlSetService x) => x.DeleteAsync(_firstSet));
        Assert.That(deleted.Success, Is.True, deleted.Message);

        var after = await Cached();
        Assert.That(reads, Is.EqualTo(2), "deleting the set dropped the cached answer");
        Assert.That(Controls(after), Is.Empty, "the public calendar shows nothing, not every set");
    }

    [Test]
    public async Task SaveSets_ChooseRemoveChooseAgain_RevivesRow_NoUniqueError()
    {
        await SaveAsync(_firstSet, _secondSet);
        var rows = await RowsAsync();
        Assert.That(rows, Has.Count.EqualTo(2));

        await SaveAsync(_firstSet);
        rows = await RowsAsync();
        Assert.That(rows.Single(x => x.ControlSetId == _secondSet).WorkflowState,
            Is.EqualTo(Constants.WorkflowStates.Removed));

        var again = await SaveAsync(_firstSet, _secondSet, _secondSet);

        Assert.That(again.Success, Is.True, again.Message);
        rows = await RowsAsync();
        Assert.That(rows, Has.Count.EqualTo(2), "no second row for the pair");
        Assert.That(rows.Select(x => x.WorkflowState), Has.All.Not.EqualTo(Constants.WorkflowStates.Removed));

        var empty = await SaveAsync();
        Assert.That(empty.Success, Is.True, empty.Message);
        Assert.That(empty.Model, Is.EquivalentTo(new[] { _firstSet, _secondSet }), "none chosen = all sets");
        Assert.That((await RowsAsync()).Select(x => x.WorkflowState),
            Has.All.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task SaveSets_SetWithoutControlOnProperty_400()
    {
        await SaveAsync(_firstSet);

        var bad = await Assert.ThrowsAsync<ComplianceRequestException>(() => SaveAsync(_secondSet, 987654));
        Assert.That(bad!.StatusCode, Is.EqualTo((int)HttpStatusCode.BadRequest));
        Assert.That(bad.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarSetNotOnProperty" }));

        var setWithoutLink = await SetWithAsync("Uden link", (await TemplateAsync("Cc kontrol",
            new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)), ControlAppliesTo.Property));
        var notOnProperty = await Assert.ThrowsAsync<ComplianceRequestException>(() => SaveAsync(setWithoutLink));
        Assert.That(notOnProperty!.StatusCode, Is.EqualTo(400), "a set with no control link on the property");

        var rows = await RowsAsync();
        Assert.That(rows.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed).Select(x => x.ControlSetId),
            Is.EqualTo(new[] { _firstSet }), "a refused save changes nothing");
    }

    [Test]
    public async Task ChosenSetLosesAllLinks_UnchosenSetsStayHidden_ResaveRefused()
    {
        await SaveAsync(_firstSet);
        await RemoveLinksOfSetAsync(_firstSet);

        var calendar = await ReadAsync();
        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));
        var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() => SaveAsync(_firstSet));

        Assert.That(Controls(calendar), Does.Not.Contain(SecondControl), "a saved choice never widens to unchosen sets");
        Assert.That(calendar.Sets, Has.Count.EqualTo(1), "only the chosen set's history");
        Assert.That(list.Model.Single(x => x.PropertyId == PropertyId).ShownSetIds, Does.Not.Contain(_secondSet));
        Assert.That(refused.StatusCode, Is.EqualTo(400));
        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarSetNotOnProperty" }));
    }

    [Test]
    public async Task OneChosenSetDeleted_TheOtherLostItsLinks_NothingFromUnchosenSetsShows()
    {
        var third = await SeedRunningControlAsync(PropertyId,
            await TemplateAsync("Ccc kontrol", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)),
            await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId));
        var thirdSet = await SetOfAsync(third.LinkId);
        await SaveAsync(_firstSet, _secondSet);
        await RemoveSetAsync(_firstSet);
        await RemoveLinksOfSetAsync(_secondSet);

        var calendar = await ReadAsync();
        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));

        Assert.That(Controls(calendar), Does.Not.Contain("Ccc kontrol"), "the unchosen set stays hidden");
        Assert.That(calendar.Sets, Has.Count.EqualTo(1), "only the chosen set left, by its history");
        Assert.That(list.Model.Single(x => x.PropertyId == PropertyId).ShownSetIds, Does.Not.Contain(thirdSet));
    }

    private async Task RemoveLinksOfSetAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var linkIds = await db.ControlTaskLinks.Where(x => x.PropertyId == PropertyId)
            .Join(db.ControlRollouts, l => l.ControlRolloutId, r => r.Id, (l, r) => new { l.Id, r.ControlSetId })
            .Where(x => x.ControlSetId == setId).Select(x => x.Id).ToListAsync();
        await db.ControlTaskLinks.Where(x => linkIds.Contains(x.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
    }

    private async Task RemoveSetAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSets.Where(x => x.Id == setId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
    }
}
