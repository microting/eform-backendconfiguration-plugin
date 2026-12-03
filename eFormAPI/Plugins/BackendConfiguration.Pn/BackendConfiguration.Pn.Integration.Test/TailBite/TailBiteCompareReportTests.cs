using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

/// <summary>"Compare properties" (roadmap A3): every property the caller manages, side by side over the last N weeks.</summary>
[TestFixture]
public class TailBiteCompareReportTests : TailBiteTestBase
{
    private const int ManagerSite = 7;

    // The clock is Thursday 2026-10-01 07:00 UTC. With 4 weeks the period is the Copenhagen weeks starting Monday 7, 14, 21
    // and 28 September 2026 (CEST, UTC+2): from 2026-09-06 22:00 UTC up to 2026-10-04 22:00 UTC.
    private static readonly DateTime PeriodStart = new(2026, 9, 6, 22, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LongAgo = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime Week(int index) => PeriodStart.AddDays(7 * index); // Monday 00:00 Copenhagen of week 0..3 (4 = after)

    private TailBiteReportsService Sut() => new(Db, NewAccess(), Clock);

    private async Task SeedManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    /// <summary>A second property with a root location of its own, enabled or not, where the site is a manager or a plain worker.</summary>
    private async Task<(int PropertyId, int RootId)> OtherPropertyAsync(string name, bool enabled = true, bool manager = true)
    {
        var other = new Property { Name = name };
        await other.Create(Db);
        await new TailBiteProperty { PropertyId = other.Id, Enabled = enabled, EnabledAt = LongAgo }.Create(Db);
        var root = new TailBiteLocation { PropertyId = other.Id, Name = name, QrCode = TailBiteDefaults.NewQrCode() };
        await root.Create(Db);
        await new PropertyWorker { PropertyId = other.Id, WorkerId = ManagerSite, TailBiteManager = manager }.Create(Db);
        return (other.Id, root.Id);
    }

    private async Task RegisterAsync(int propertyId, int locationId, DateTime effectiveAt, int minor, int severe,
        bool cancelled = false, bool countUnknown = false)
    {
        var reg = new TailBiteRegistration
        {
            PropertyId = propertyId, SiteId = ManagerSite, ClientUuid = Guid.NewGuid(),
            RegisteredAt = effectiveAt, ReceivedAt = effectiveAt, EffectiveAt = effectiveAt,
            CancelledAt = cancelled ? effectiveAt : null, CancelledBySiteId = cancelled ? ManagerSite : null
        };
        await reg.Create(Db);
        await new TailBiteRegistrationLocation
        {
            RegistrationId = reg.Id, LocationId = locationId, MinorCount = minor, SevereCount = severe, CountUnknown = countUnknown
        }.Create(Db);
    }

    private async Task<TailBiteOccupancy> PigsAsync(int locationId, int pigCount, DateTime validFrom)
    {
        var o = new TailBiteOccupancy
        {
            LocationId = locationId, PigCount = pigCount, Source = TailBiteOccupancySource.Manual, ValidFrom = validFrom
        };
        await o.Create(Db);
        return o;
    }

    // Timestamps are stored without a kind (UTC), as the database hands them back. Each outbreak takes its own location.
    private async Task<TailBiteOutbreak> OutbreakAsync(int locationId, DateTime openedAt, DateTime? closedAt = null)
    {
        var o = new TailBiteOutbreak
        {
            PropertyId = PropertyId, LocationId = locationId, RuleId = RuleId, RuleVersion = 1, OpenedByRegistrationId = 1,
            OpenedAt = DateTime.SpecifyKind(openedAt, DateTimeKind.Unspecified),
            ClosedAt = closedAt is { } c ? DateTime.SpecifyKind(c, DateTimeKind.Unspecified) : null
        };
        await o.Create(Db);
        return o;
    }

    private async Task<TailBitePropertyComparison> OwnRowAsync(int weeks = 4)
        => (await Sut().CompareAsync(ManagerSite, weeks)).Properties.Single(p => p.PropertyId == PropertyId);

    [Test]
    public async Task Compare_ListsEveryEnabledPropertyTheCallerManages_AndNoOther()
    {
        await SeedManagerAsync();
        var (managed, managedRoot) = await OtherPropertyAsync("Eksempelgården I/S");
        var (notManager, notManagerRoot) = await OtherPropertyAsync("Skovgården", manager: false);
        var (switchedOff, switchedOffRoot) = await OtherPropertyAsync("Holmgården", enabled: false);
        await RegisterAsync(managed, managedRoot, Week(1), 3, 1);
        await RegisterAsync(notManager, notManagerRoot, Week(1), 9, 9);
        await RegisterAsync(switchedOff, switchedOffRoot, Week(1), 9, 9);

        var report = await Sut().CompareAsync(ManagerSite, 4);

        Assert.That(report.Properties.Select(p => p.PropertyId), Is.EquivalentTo(new[] { PropertyId, managed }));
        var managedRow = report.Properties.Single(p => p.PropertyId == managed);
        Assert.That(managedRow.Name, Is.EqualTo("Eksempelgården I/S"));
        Assert.That(managedRow.Bitten, Is.EqualTo(4));
        Assert.That(report.Weeks, Is.EqualTo(new[] { Week(0), Week(1), Week(2), Week(3) }));
        Assert.That(report.Weeks.All(w => w.Kind == DateTimeKind.Utc));
    }

    [Test]
    public async Task Compare_ACallerWhoManagesNothing_GetsNoRows()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite); // a worker, not a manager
        await RegisterAsync(PropertyId, Pen309Id, Week(1), 3, 0);

        var report = await Sut().CompareAsync(ManagerSite, 4);

        Assert.That(report.Properties, Is.Empty);
        Assert.That(report.Weeks, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task Compare_CountsBittenAndSevere_LeavingOutCancelledAndImportedRows()
    {
        await SeedManagerAsync();
        await RegisterAsync(PropertyId, Pen309Id, Week(0).AddHours(5), 4, 1);
        await RegisterAsync(PropertyId, Pen310Id, Week(3).AddDays(2), 2, 3);
        await RegisterAsync(PropertyId, Pen309Id, Week(1), 10, 10, cancelled: true);
        await RegisterAsync(PropertyId, Pen309Id, Week(1), 10, 10, countUnknown: true);

        var row = await OwnRowAsync();

        Assert.That(row.Bitten, Is.EqualTo(10));
        Assert.That(row.Severe, Is.EqualTo(4));
        Assert.That(row.ShareSevere, Is.EqualTo(0.4).Within(1e-9));
        Assert.That(row.Name, Is.EqualTo("Ejendom Test"));
    }

    [Test]
    public async Task Compare_NoBittenPigs_HasNoSevereShare()
    {
        await SeedManagerAsync();

        var row = await OwnRowAsync();

        Assert.That(row.Bitten, Is.EqualTo(0));
        Assert.That(row.ShareSevere, Is.Null);
        Assert.That(row.Outbreaks, Is.EqualTo(0));
        Assert.That(row.MedianDaysToClose, Is.Null);
    }

    [Test]
    public async Task Compare_PeriodStartsAtCopenhagenMondayMidnight()
    {
        await SeedManagerAsync();
        await RegisterAsync(PropertyId, Pen309Id, PeriodStart.AddSeconds(-1), 5, 5); // Sunday 23:59:59 in Copenhagen
        await RegisterAsync(PropertyId, Pen310Id, PeriodStart, 1, 0);                  // Monday 00:00 in Copenhagen
        await RegisterAsync(PropertyId, Pen501Id, Week(4), 7, 7);                      // the Monday after the current week
        await OutbreakAsync(Pen309Id, PeriodStart.AddSeconds(-1));
        await OutbreakAsync(Pen310Id, PeriodStart);

        var row = await OwnRowAsync();

        Assert.That(row.Bitten, Is.EqualTo(1));
        Assert.That(row.Severe, Is.EqualTo(0));
        Assert.That(row.Outbreaks, Is.EqualTo(1));
    }

    [Test]
    public async Task Compare_Per100_AveragesTheWeeks_WithTheCountsRolledUpToTheRoot()
    {
        await SeedManagerAsync();
        // No count on the root: Stald A and Stald B add up to 400.
        await PigsAsync(StableAId, 200, LongAgo);
        await PigsAsync(StableBId, 200, LongAgo);
        await RegisterAsync(PropertyId, Pen309Id, Week(2).AddDays(3), 6, 2); // 8 of 400 = 2.0 per 100 that week

        var row = await OwnRowAsync();

        Assert.That(row.Per100Missing, Is.False);
        Assert.That(row.Per100PerWeek, Is.EqualTo(0.5)); // (0 + 0 + 2.0 + 0) / 4
    }

    [Test]
    public async Task Compare_Per100_TakesTheCountValidAtEachWeeksEnd()
    {
        await SeedManagerAsync();
        await PigsAsync(RootId, 400, LongAgo);
        await PigsAsync(RootId, 200, Week(2).AddDays(2)); // Wednesday of week 2: weeks 2 and 3 count 200 pigs
        await RegisterAsync(PropertyId, Pen309Id, Week(0).AddDays(1), 4, 0); // 4 of 400 = 1.0
        await RegisterAsync(PropertyId, Pen309Id, Week(3).AddDays(1), 6, 0); // 6 of 200 = 3.0

        var row = await OwnRowAsync();

        // 200 throughout would give 1.25 and 400 throughout 0.625.
        Assert.That(row.Per100PerWeek, Is.EqualTo(1.0));
        Assert.That(row.Per100Missing, Is.False);
    }

    [Test]
    public async Task Compare_Per100_RoundsToOneDecimal()
    {
        await SeedManagerAsync();
        await PigsAsync(RootId, 300, LongAgo);
        await RegisterAsync(PropertyId, Pen309Id, Week(1), 1, 0); // 1 of 300 = 0.333.. per 100, averaged over 4 weeks: 0.0833..

        var row = await OwnRowAsync();

        Assert.That(row.Per100PerWeek, Is.EqualTo(0.1));
    }

    [Test]
    public async Task Compare_Per100_IsMissing_WhenTheCountStartsInsideThePeriod()
    {
        await SeedManagerAsync();
        await PigsAsync(RootId, 400, Week(1).AddDays(1));
        await RegisterAsync(PropertyId, Pen309Id, Week(2), 4, 0);

        var row = await OwnRowAsync();

        Assert.That(row.Per100PerWeek, Is.Null);
        Assert.That(row.Per100Missing, Is.True);
        Assert.That(row.Bitten, Is.EqualTo(4));
    }

    [Test]
    public async Task Compare_Per100_IsMissing_WhenACountIsZero()
    {
        await SeedManagerAsync();
        await PigsAsync(RootId, 0, LongAgo);
        await RegisterAsync(PropertyId, Pen309Id, Week(2), 4, 0);

        var row = await OwnRowAsync();

        Assert.That(row.Per100PerWeek, Is.Null);
        Assert.That(row.Per100Missing, Is.True);
    }

    [Test]
    public async Task Compare_Per100_IsMissing_WithoutAnyCount_AndIgnoresRemovedCounts()
    {
        await SeedManagerAsync();
        var (other, otherRoot) = await OtherPropertyAsync("Eksempelgården I/S");
        await PigsAsync(otherRoot, 100, LongAgo);
        await (await PigsAsync(RootId, 400, LongAgo)).Delete(Db);

        var report = await Sut().CompareAsync(ManagerSite, 4);

        Assert.That(report.Properties.Single(p => p.PropertyId == PropertyId).Per100Missing, Is.True);
        // The other property's count is its own: it has a whole-period count and no bites.
        var otherRow = report.Properties.Single(p => p.PropertyId == other);
        Assert.That(otherRow.Per100Missing, Is.False);
        Assert.That(otherRow.Per100PerWeek, Is.EqualTo(0.0));
    }

    [Test]
    public async Task Compare_Outbreaks_CountsThoseOpenedInThePeriod_WithTheMedianCopenhagenDaysToClose()
    {
        await SeedManagerAsync();
        // Opened 23:00 and closed 01:00 the next day in Copenhagen: 1 day (calendar days, not elapsed hours).
        await OutbreakAsync(Pen309Id, Week(0).AddHours(23), Week(0).AddHours(25));
        await OutbreakAsync(Pen310Id, Week(1), Week(1).AddDays(2));
        await OutbreakAsync(Pen501Id, Week(1), Week(1).AddDays(4).AddHours(20));  // Friday 20:00 Copenhagen: 4 days
        await OutbreakAsync(StableAId, Week(0), Week(0).AddDays(10));
        await OutbreakAsync(StableBId, Week(3));                                 // still open: counted, no days
        await OutbreakAsync(SectionId, Week(0).AddDays(-3), Week(1));            // opened before the period: left out
        await (await OutbreakAsync(RootId, Week(1), Week(1).AddDays(1))).Delete(Db);

        var row = await OwnRowAsync();

        Assert.That(row.Outbreaks, Is.EqualTo(5));
        Assert.That(row.MedianDaysToClose, Is.EqualTo(3.0)); // days 1, 2, 4, 10
    }

    [Test]
    public async Task Compare_MedianOfAnOddCount_IsTheMiddleOne()
    {
        await SeedManagerAsync();
        // Seeded out of order (6, 1, 5 days): the median sorts them first.
        await OutbreakAsync(Pen501Id, Week(0), Week(0).AddDays(6));
        await OutbreakAsync(Pen309Id, Week(0), Week(0).AddDays(1));
        await OutbreakAsync(Pen310Id, Week(0), Week(0).AddDays(5));

        var row = await OwnRowAsync();

        Assert.That(row.MedianDaysToClose, Is.EqualTo(5.0));
    }

    [TestCase(4)]
    [TestCase(52)]
    public async Task Compare_AcceptsWeeks4To52(int weeks)
    {
        await SeedManagerAsync();

        var report = await Sut().CompareAsync(ManagerSite, weeks);

        Assert.That(report.Weeks, Has.Count.EqualTo(weeks));
        Assert.That(report.Weeks[^1], Is.EqualTo(Week(3)));
    }

    [TestCase(3)]
    [TestCase(53)]
    public async Task Compare_RefusesWeeksOutside4To52(int weeks)
    {
        await SeedManagerAsync();
        await Assert.ThatAsync(() => Sut().CompareAsync(ManagerSite, weeks), Throws.TypeOf<TailBiteValidationException>());
    }
}
