#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Creating and withdrawing a property's share link (p5s2): one live link per property under the property lock, the
/// creator's language kept, an end date before today refused (the end date itself works). Module on; today "Wed w4".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarLinkTests : SharedCalendarTestBase
{
    private readonly IUserService _admin = Substitute.For<IUserService>();
    private Language _danish = null!;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton(_admin);
        SharedCalendarRegistrations.Add(services);
    }

    [SetUp]
    public async Task AnAdminAndAControl()
    {
        _danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        _admin.ClearReceivedCalls();
        _admin.UserId.Returns(7);
        _admin.GetCurrentUserLanguage().Returns(Task.FromResult(_danish));
        var group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        var template = await TemplateAsync("Link", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        await SeedRunningControlAsync(PropertyId, template, group);
    }

    private Task<OperationDataResult<SharedCalendarLinkModel>> CreateAsync(string? expiresAt = null,
        int? propertyId = null) =>
        RequestAsync((SharedCalendarService x) => x.CreateLinkAsync(propertyId ?? PropertyId,
            new SharedCalendarLinkCreateModel { ExpiresAt = expiresAt }, CancellationToken.None));

    private async Task<List<SharedCalendarLink>> RowsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.SharedCalendarLinks.AsNoTracking().Where(x => x.PropertyId == PropertyId).OrderBy(x => x.Id)
            .ToListAsync();
    }

    [Test]
    public async Task CreateLink_WithdrawsTheLiveOne_StoresCreatorLanguage()
    {
        var first = await CreateAsync();
        var second = await CreateAsync("2026-12-31");

        Assert.That(second.Model.Code, Is.Not.EqualTo(first.Model.Code));
        Assert.That(second.Model.ExpiresAt, Is.EqualTo("2026-12-31"));
        var rows = await RowsAsync();
        Assert.That(rows, Has.Count.EqualTo(2));
        Assert.That(rows[0].RevokedAt, Is.Not.Null);
        Assert.That(rows[0].RevokedByUserId, Is.EqualTo(7));
        Assert.That(rows[0].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(rows[1].RevokedAt, Is.Null);
        Assert.That(rows[1].WorkflowState, Is.Not.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(rows[1].LanguageId, Is.EqualTo(_danish.Id));
        Assert.That(rows[1].CreatedByUserId, Is.EqualTo(7));
        Assert.That(rows[1].ExpiresAt, Is.EqualTo(new DateTime(2026, 12, 31)));

        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));
        Assert.That(list.Model.Single(x => x.PropertyId == PropertyId).Link!.Code, Is.EqualTo(second.Model.Code));
    }

    [Test]
    public async Task CreateLink_TwoParallel_OneLiveRow()
    {
        var results = await Task.WhenAll(CreateAsync(), CreateAsync());

        Assert.That(results.All(x => x.Success), Is.True);
        var rows = await RowsAsync();
        Assert.That(rows, Has.Count.EqualTo(2));
        Assert.That(rows.Count(x => x.RevokedAt == null && x.WorkflowState != Constants.WorkflowStates.Removed),
            Is.EqualTo(1));
    }

    [Test]
    public async Task CreateLink_ExpiresBeforeToday_400()
    {
        var yesterday = Key(Today.AddDays(-1));
        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CreateAsync(yesterday));

        Assert.That(thrown!.StatusCode, Is.EqualTo(400));
        Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarExpiryInPast" }));
        Assert.That(await RowsAsync(), Is.Empty);
    }

    [Test]
    public async Task CreateLink_ExpiresToday_Works()
    {
        var created = await CreateAsync(Key(Today));

        Assert.That(created.Success, Is.True);
        Assert.That(created.Model.ExpiresAt, Is.EqualTo(Key(Today)));
    }

    [TestCase("31-12-2026")]
    [TestCase("2026-12-31T00:00:00Z")]
    [TestCase("garbage")]
    public async Task CreateLink_MalformedDate_400(string expiresAt)
    {
        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CreateAsync(expiresAt));

        Assert.That(thrown!.StatusCode, Is.EqualTo(400));
        Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarDatesInvalid" }));
    }

    [Test]
    public async Task CreateLink_UnknownProperty_404()
    {
        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CreateAsync(null, int.MaxValue));

        Assert.That(thrown!.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task CreateLink_LivePropertyWithoutControlLink_404()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var property = new Property { Name = "Uden kontrol" };
        await property.Create(db);
        var bare = property.Id;

        var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => CreateAsync(null, bare));

        Assert.That(thrown!.StatusCode, Is.EqualTo(404));
        Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarNotFound" }));
        Assert.That(await db.SharedCalendarLinks.AsNoTracking().CountAsync(x => x.PropertyId == bare), Is.Zero);
    }

    [Test]
    public async Task WithdrawLink_SetsRevokedAtAndUser_RemovesRow()
    {
        await CreateAsync();

        var result = await RequestAsync((SharedCalendarService x) =>
            x.WithdrawLinkAsync(PropertyId, CancellationToken.None));

        Assert.That(result.Success, Is.True);
        var row = (await RowsAsync()).Single();
        Assert.That(row.RevokedAt, Is.Not.Null);
        Assert.That(row.RevokedByUserId, Is.EqualTo(7));
        Assert.That(row.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        var list = await RequestAsync((SharedCalendarService x) => x.ListAsync(CancellationToken.None));
        Assert.That(list.Model.Single(x => x.PropertyId == PropertyId).Link, Is.Null);
    }

    [Test]
    public async Task WithdrawLink_NoLiveLink_200()
    {
        var result = await RequestAsync((SharedCalendarService x) =>
            x.WithdrawLinkAsync(PropertyId, CancellationToken.None));

        Assert.That(result.Success, Is.True);
        Assert.That(await RowsAsync(), Is.Empty);
    }

    [Test]
    public async Task FindLiveLink_ExpiryDayWorks_DayAfterNot_WithdrawnNot()
    {
        var created = await CreateAsync(Key(Today));
        var code = created.Model.Code;
        var today = DateOnly.FromDateTime(Today);

        Assert.That(await FindAsync(code, today), Is.Not.Null);
        Assert.That(await FindAsync(code, today.AddDays(1)), Is.Null);
        // A first character the code does not start with, in either case: "x" + code[1..] matched the code itself
        // whenever it started with x or X (the column compares case-insensitively), about 1 run in 32.
        var otherFirst = char.ToLowerInvariant(code[0]) == 'x' ? 'y' : 'x';
        Assert.That(await FindAsync(otherFirst + code[1..], today), Is.Null);
        await RequestAsync((SharedCalendarService x) => x.WithdrawLinkAsync(PropertyId, CancellationToken.None));
        Assert.That(await FindAsync(code, today), Is.Null);
    }

    private Task<SharedCalendarLink?> FindAsync(string code, DateOnly today) =>
        RequestAsync((SharedCalendarService x) => x.FindLiveLinkAsync(code, today, CancellationToken.None));
}
