using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

[TestFixture]
public class TailBiteReportsServiceTests : TailBiteTestBase
{
    private const int ManagerSite = 7;
    private const int WorkerSite = 8;

    // The clock is 2026-10-01 07:00 UTC, 09:00 in Copenhagen (CEST, UTC+2). Twelve months back is 2025-10-01 00:00 in
    // Copenhagen, still summer time: 2025-09-30 22:00 UTC.
    private static readonly DateTime TwelveMonthsStart = new(2025, 9, 30, 22, 0, 0, DateTimeKind.Utc);
    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private TailBiteReportsService Sut() => new(Db, NewAccess(), Clock);

    private async Task SeedManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    // A location has at most one open outbreak (the unique OpenKey index), so each outbreak takes its own location.
    private async Task<TailBiteOutbreak> OutbreakAsync(DateTime openedAt, int locationId, int? propertyId = null)
    {
        // OpenedAt is stored without a kind, as the database hands it back.
        var o = new TailBiteOutbreak
        {
            PropertyId = propertyId ?? PropertyId, LocationId = locationId, RuleId = RuleId, RuleVersion = 1,
            OpenedAt = DateTime.SpecifyKind(openedAt, DateTimeKind.Unspecified), OpenedByRegistrationId = 1
        };
        await o.Create(Db);
        return o;
    }

    private async Task<TailBiteRiskAssessment> AssessAsync(TailBiteOutbreak outbreak, params TailBiteFactor[] yes)
    {
        var a = new TailBiteRiskAssessment
        {
            OutbreakId = outbreak.Id, AssessedBySiteId = ManagerSite, AssessedAt = Now,
            Water = yes.Contains(TailBiteFactor.Water), Feed = yes.Contains(TailBiteFactor.Feed),
            ActivityMaterial = yes.Contains(TailBiteFactor.ActivityMaterial), Climate = yes.Contains(TailBiteFactor.Climate),
            Health = yes.Contains(TailBiteFactor.Health), Management = yes.Contains(TailBiteFactor.Management)
        };
        await a.Create(Db);
        return a;
    }

    private static int YesFor(TailBiteFactorReport report, TailBiteFactor factor)
        => report.Factors.Single(f => f.Factor == factor).Yes;

    [Test]
    public async Task Factors_CountsYesPerFactor_MostFirst_AndUnassessedSeparately()
    {
        await SeedManagerAsync();
        await AssessAsync(await OutbreakAsync(Now.AddDays(-3), Pen309Id), TailBiteFactor.Feed, TailBiteFactor.Climate);
        await AssessAsync(await OutbreakAsync(Now.AddDays(-40), Pen310Id), TailBiteFactor.Feed);
        await AssessAsync(await OutbreakAsync(Now.AddDays(-100), Pen501Id));
        await OutbreakAsync(Now.AddDays(-1), StableAId); // not assessed yet

        var report = await Sut().FactorsAsync(ManagerSite, PropertyId, 12);

        Assert.That(report.Outbreaks, Is.EqualTo(4));
        Assert.That(report.Assessed, Is.EqualTo(3));
        Assert.That(report.NotAssessed, Is.EqualTo(1));
        // All six factors, most yes answers first; a tie keeps the factor order.
        Assert.That(report.Factors.Select(f => (f.Factor, f.Yes)), Is.EqualTo(new[]
        {
            (TailBiteFactor.Feed, 2), (TailBiteFactor.Climate, 1), (TailBiteFactor.Water, 0),
            (TailBiteFactor.ActivityMaterial, 0), (TailBiteFactor.Health, 0), (TailBiteFactor.Management, 0)
        }));
        Assert.That(report.From, Is.EqualTo(TwelveMonthsStart));
        Assert.That(report.From.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(report.To, Is.EqualTo(Now));
    }

    [Test]
    public async Task Factors_Window_StartsAtCopenhagenMidnight_MonthsBack()
    {
        await SeedManagerAsync();
        await AssessAsync(await OutbreakAsync(TwelveMonthsStart.AddSeconds(-1), Pen309Id), TailBiteFactor.Water); // the evening before
        await AssessAsync(await OutbreakAsync(TwelveMonthsStart, Pen310Id), TailBiteFactor.Health);              // the first instant

        var twelve = await Sut().FactorsAsync(ManagerSite, PropertyId, 12);
        Assert.That(twelve.Outbreaks, Is.EqualTo(1));
        Assert.That(YesFor(twelve, TailBiteFactor.Health), Is.EqualTo(1));
        Assert.That(YesFor(twelve, TailBiteFactor.Water), Is.EqualTo(0));

        // Six months back is 2026-04-01 00:00 in Copenhagen (CEST): 2026-03-31 22:00 UTC. Neither outbreak is in it.
        var six = await Sut().FactorsAsync(ManagerSite, PropertyId, 6);
        Assert.That(six.From, Is.EqualTo(new DateTime(2026, 3, 31, 22, 0, 0, DateTimeKind.Utc)));
        Assert.That(six.Outbreaks, Is.EqualTo(0));
        Assert.That(six.Factors.Select(f => f.Yes), Is.All.EqualTo(0));
        Assert.That(six.Factors, Has.Count.EqualTo(6));
    }

    [Test]
    public async Task Factors_LeavesOutOtherProperties_AndRemovedOutbreaks()
    {
        await SeedManagerAsync();
        await AssessAsync(await OutbreakAsync(Now.AddDays(-2), Pen309Id), TailBiteFactor.Feed);
        var removed = await OutbreakAsync(Now.AddDays(-2), Pen310Id);
        await AssessAsync(removed, TailBiteFactor.Feed);
        await removed.Delete(Db);

        var other = new Property { Name = "Eksempelgården I/S" };
        await other.Create(Db);
        await new TailBiteProperty { PropertyId = other.Id, Enabled = true, EnabledAt = Now }.Create(Db);
        var otherRoot = new TailBiteLocation { PropertyId = other.Id, Name = "Ejendom", QrCode = TailBiteDefaults.NewQrCode() };
        await otherRoot.Create(Db);
        await new PropertyWorker { PropertyId = other.Id, WorkerId = ManagerSite, TailBiteManager = true }.Create(Db);
        await AssessAsync(await OutbreakAsync(Now.AddDays(-2), locationId: otherRoot.Id, propertyId: other.Id), TailBiteFactor.Feed, TailBiteFactor.Water);

        var report = await Sut().FactorsAsync(ManagerSite, PropertyId, 12);

        Assert.That(report.Outbreaks, Is.EqualTo(1));
        Assert.That(YesFor(report, TailBiteFactor.Feed), Is.EqualTo(1));
        Assert.That(YesFor(report, TailBiteFactor.Water), Is.EqualTo(0));
    }

    [Test]
    public async Task Factors_IgnoresARemovedAssessment_TheOutbreakCountsAsNotAssessed()
    {
        await SeedManagerAsync();
        var outbreak = await OutbreakAsync(Now.AddDays(-5), Pen309Id);
        var assessment = await AssessAsync(outbreak, TailBiteFactor.Management);
        await assessment.Delete(Db);

        var report = await Sut().FactorsAsync(ManagerSite, PropertyId, 12);

        Assert.That(report.Outbreaks, Is.EqualTo(1));
        Assert.That(report.Assessed, Is.EqualTo(0));
        Assert.That(report.NotAssessed, Is.EqualTo(1));
        Assert.That(YesFor(report, TailBiteFactor.Management), Is.EqualTo(0));
    }

    [Test]
    public async Task Factors_RefusesAWorker_AMissingProperty_AndASwitchedOffOne_Alike()
    {
        await SeedManagerAsync();
        await SeedWorkerAsync(WorkerSite);
        await OutbreakAsync(Now.AddDays(-1), Pen309Id);

        await AssertRefused(() => Sut().FactorsAsync(WorkerSite, PropertyId, 12));
        await AssertRefused(() => Sut().FactorsAsync(ManagerSite, PropertyId + 1000, 12));

        var tailBite = Db.TailBiteProperties.Single(t => t.PropertyId == PropertyId);
        tailBite.Enabled = false;
        await tailBite.Update(Db);
        await AssertRefused(() => Sut().FactorsAsync(ManagerSite, PropertyId, 12));
    }

    [TestCase(0)]
    [TestCase(37)]
    public async Task Factors_RefusesMonthsOutside1To36(int months)
    {
        await SeedManagerAsync();
        await Assert.ThatAsync(() => Sut().FactorsAsync(ManagerSite, PropertyId, months), Throws.TypeOf<TailBiteValidationException>());
    }
}
