#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceProperties;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Properties;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The old Ejendomme page's rules after Q-R7b and Q-R7c (René: A, A): Update refuses any save whose CHR + CVR another
/// live property holds, even a pair the property already shared, and checks the licence only for a number no live
/// property uses yet; Create counts distinct numbers.
/// Today's Create duplicate check (the same CHR and CVR, empty values alike) is unchanged. Unique numbers per test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class OldPropertyRulesTests : LederWorkerTestBase
{
    private const int NoLimit = 100000;

    private static string Unique(int digits) =>
        string.Concat(Enumerable.Range(0, digits).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private async Task<int> CreateAsync(string chr, string cvr)
    {
        var result = await CreateWithLimitsAsync(chr, cvr, NoLimit, NoLimit);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private Task<OperationDataResult<int>> CreateWithLimitsAsync(
        string chr, string cvr, int maxChr, int maxCvr) =>
        BackendConfigurationPropertiesServiceHelper.Create(new PropertyCreateModel
        {
            Name = $"Gammel {Guid.NewGuid():N}", Address = "Testvej 1", Chr = chr, Cvr = cvr, MainMailAddress = "",
            LanguagesIds = []
        }, Core, ActorId, BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!, maxChr, maxCvr);

    private async Task<string?> CreateRefusalAsync(string chr, string cvr, int maxCvr = NoLimit)
    {
        var result = await CreateWithLimitsAsync(chr, cvr, NoLimit, maxCvr);
        return result.Success ? null : result.Message;
    }

    private async Task<string?> UpdateRefusalAsync(int id, string? chr, string? cvr, int? maxChr = null, int? maxCvr = null)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var current = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id);
        var result = await BackendConfigurationPropertiesServiceHelper.Update(new PropertiesUpdateModel
        {
            Id = id, Name = current.Name, Address = current.Address, Chr = chr, Cvr = cvr, LanguagesIds = [],
            MainMailAddress = ""
        }, Core, ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!,
            null, maxChrNumbers: maxChr, maxCvrNumbers: maxCvr);
        return result.Success ? null : result.Message;
    }

    private async Task SetPairAsync(int id, string chr, string cvr)
    {
        var property = await BackendConfigurationPnDbContext!.Properties.SingleAsync(x => x.Id == id);
        property.CHR = chr;
        property.CVR = cvr;
        await property.Update(BackendConfigurationPnDbContext);
    }

    /// <summary>The distinct non-empty CVR numbers on live properties.</summary>
    private async Task<int> CvrNumbersInUseAsync() =>
        (await BackendConfigurationPnDbContext!.Properties.AsNoTracking()
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed && x.CVR != null && x.CVR != "")
            .Select(x => x.CVR).Distinct().ToListAsync()).Count;

    [Test]
    public async Task Update_OfAPropertyThatAlreadySharesItsPair_IsRefused()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        await CreateAsync(chr, cvr);
        var second = await CreateAsync(Unique(6), cvr);
        await SetPairAsync(second, chr, cvr);

        Assert.That(await UpdateRefusalAsync(second, chr, cvr), Is.EqualTo("PropertyAlreadyExists"),
            "no before/after comparison: a shared pair is refused even when unchanged");
        Assert.That(await UpdateRefusalAsync(second, Unique(6), cvr), Is.Null, "moving to a free pair saves");
    }

    [Test]
    public async Task Update_ThatMovesOntoAPairAnotherLivePropertyHolds_IsRefused()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        await CreateAsync(chr, cvr);
        var other = await CreateAsync(Unique(6), cvr);

        Assert.That(await UpdateRefusalAsync(other, chr, cvr), Is.EqualTo("PropertyAlreadyExists"));
        Assert.That(await UpdateRefusalAsync(other, Unique(6), cvr), Is.Null, "a free pair saves");
    }

    [Test]
    public async Task Update_ChecksTheLicenceOnlyForANumberNotInUse()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        var id = await CreateAsync(chr, cvr);
        var otherCvr = Unique(8);
        await CreateAsync(Unique(6), otherCvr);
        var cvrInUse = await CvrNumbersInUseAsync();

        Assert.That(await UpdateRefusalAsync(id, chr, cvr, maxCvr: 0), Is.Null,
            "an unchanged number over the limit keeps saving");
        Assert.That(await UpdateRefusalAsync(id, chr, otherCvr, maxCvr: 0), Is.Null,
            "a number another live property uses takes no new licence");
        Assert.That(await UpdateRefusalAsync(id, chr, cvr), Is.Null, "back to its own number");
        Assert.That(await UpdateRefusalAsync(id, chr, Unique(8), maxCvr: cvrInUse - 1),
            Is.EqualTo("MaxCvrNumbersReached"));
        Assert.That(await UpdateRefusalAsync(id, chr, Unique(8), maxCvr: cvrInUse), Is.Null,
            "this property's own old number frees its licence");
    }

    [Test]
    public async Task Create_CountsDistinctNumbers()
    {
        var cvr = Unique(8);
        await CreateAsync(Unique(6), cvr);
        await CreateAsync(Unique(6), cvr);
        var inUse = await CvrNumbersInUseAsync();

        Assert.That(await CreateRefusalAsync(Unique(6), cvr, maxCvr: inUse), Is.Null, "a number in use is allowed");
        Assert.That(await CreateRefusalAsync(Unique(6), Unique(8), maxCvr: inUse), Is.EqualTo("MaxCvrNumbersReached"));
        Assert.That(await CreateRefusalAsync(Unique(6), Unique(8), maxCvr: inUse + 1), Is.Null);
    }

    [Test]
    public async Task Create_KeepsTodaysDuplicateCheck()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        await CreateAsync(chr, cvr);

        Assert.That(await CreateRefusalAsync(chr, cvr), Is.EqualTo("PropertyAlreadyExists"));
    }
}
