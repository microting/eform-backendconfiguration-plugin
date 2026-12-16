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

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test.TailBite;

// The clock stands at Thursday 2026-10-01 07:00 UTC (09:00 in Copenhagen): this week is the one of Monday 2026-09-28, and the
// default range is the 12 weeks 2026-07-13 .. 2026-09-28.
[TestFixture]
public class TailBiteOverviewServiceTests : TailBiteTestBase
{
    private const int ManagerSite = 7;   // also the site SeedRegistrationAsync registers as
    private const int WorkerSite = 8;

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    private TailBiteOverviewService Sut() => new(Db, NewAccess(), Clock);

    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    // Runs after the base class's table reset.
    [SetUp]
    public async Task SeedTreeWithManagerAsync()
    {
        await SeedTreeAsync();
        await SeedWorkerAsync(ManagerSite, manager: true);
    }

    private async Task<int> LocationAsync(int parentId, string name)
    {
        var l = new TailBiteLocation { PropertyId = PropertyId, ParentId = parentId, Name = name, QrCode = TailBiteDefaults.NewQrCode() };
        await l.Create(Db);
        return l.Id;
    }

    private async Task<TailBiteOutbreak> OutbreakAsync(int locationId, bool closed = false, params int[] rowIds)
    {
        var o = new TailBiteOutbreak
        {
            PropertyId = PropertyId, LocationId = locationId, RuleId = RuleId, RuleVersion = 1, OpenedAt = Now, OpenedByRegistrationId = 1,
            ClosedAt = closed ? Now : null, ClosedBySiteId = closed ? ManagerSite : null
        };
        await o.Create(Db);
        foreach (var rowId in rowIds)
            await new TailBiteOutbreakLink { OutbreakId = o.Id, RegistrationLocationId = rowId }.Create(Db);
        return o;
    }

    private async Task<TailBiteRiskAssessment> AssessmentAsync(int outbreakId)
    {
        var a = new TailBiteRiskAssessment { OutbreakId = outbreakId, AssessedBySiteId = ManagerSite, AssessedAt = Now };
        await a.Create(Db);
        return a;
    }

    private async Task<TailBiteAssessmentAction> ActionAsync(int assessmentId, DateTime followUpDate, bool done = false, bool withdrawn = false)
    {
        var a = new TailBiteAssessmentAction
        {
            AssessmentId = assessmentId, Factor = TailBiteFactor.Feed, Description = "Mere halm", ResponsibleSiteId = ManagerSite,
            FollowUpDate = followUpDate, DoneAt = done ? Now : null, DoneBySiteId = done ? ManagerSite : null,
            WithdrawnAt = withdrawn ? Now : null, WithdrawnReason = withdrawn ? "Ikke nødvendig" : null
        };
        await a.Create(Db);
        return a;
    }

    private async Task OccupancyAsync(int locationId, int pigCount, DateTime validFrom)
        => await new TailBiteOccupancy { LocationId = locationId, PigCount = pigCount, Source = TailBiteOccupancySource.Manual, ValidFrom = validFrom }
            .Create(Db);

    // ---------- weeks ----------

    [Test]
    public async Task DefaultRange_IsTheLast12CopenhagenWeeks_EndingThisWeek()
    {

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.Weeks.Select(w => w.WeekStart), Is.EqualTo(Enumerable.Range(0, 12)
            .Select(i => new DateOnly(2026, 7, 13).AddDays(7 * i).ToString("yyyy-MM-dd"))));
        Assert.That(overview.Weekly.Select(w => w.WeekStart), Is.EqualTo(overview.Weeks.Select(w => w.WeekStart)));
        Assert.That(overview.Weekly.All(w => w.Minor == 0 && w.Severe == 0), Is.True);
    }

    // Sunday 23:30 UTC is Monday 01:30 in Copenhagen (summer time): the registration belongs to the next week.
    [Test]
    public async Task SundayLateUtc_LandsInTheNextCopenhagenWeek()
    {
        await SeedRegistrationAsync(Utc(9, 27, 23, 30), false, (Pen309Id, 1, 0));
        await SeedRegistrationAsync(Utc(9, 27, 21, 30), false, (Pen309Id, 2, 0));   // Sunday 23:30 in Copenhagen

        var weekly = (await Sut().OverviewAsync(ManagerSite, PropertyId, null, null)).Weekly;

        Assert.That(weekly[^1], Is.EqualTo(new OverviewWeekCount("2026-09-28", 1, 0)));
        Assert.That(weekly[^2], Is.EqualTo(new OverviewWeekCount("2026-09-21", 2, 0)));
    }

    [Test]
    public async Task FromAndTo_SnapToWholeWeeks()
    {
        await SeedRegistrationAsync(Utc(9, 16, 10), false, (Pen309Id, 1, 0));
        await SeedRegistrationAsync(Utc(9, 30, 10), false, (Pen309Id, 0, 1));   // after the range, still in the last 7 days

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, "2026-09-02", "2026-09-20");

        Assert.That(overview.Weeks.Select(w => w.WeekStart), Is.EqualTo(new[] { "2026-08-31", "2026-09-07", "2026-09-14" }));
        Assert.That(overview.Weekly.Select(w => (w.WeekStart, w.Minor, w.Severe)),
            Is.EqualTo(new[] { ("2026-08-31", 0, 0), ("2026-09-07", 0, 0), ("2026-09-14", 1, 0) }));
        Assert.That(overview.Heat.Single(h => h.LocationId == StableAId).Weekly, Is.EqualTo(new[] { 0, 0, 1 }));
        Assert.That(overview.Kpis.Last7, Is.EqualTo(new OverviewLast7(0, 1)));

        var fromOnly = await Sut().OverviewAsync(ManagerSite, PropertyId, "2026-09-16", null);
        Assert.That(fromOnly.Weeks.Select(w => w.WeekStart), Is.EqualTo(new[] { "2026-09-14", "2026-09-21", "2026-09-28" }));
        var toOnly = await Sut().OverviewAsync(ManagerSite, PropertyId, null, "2026-09-20");
        Assert.That(toOnly.Weeks.Select(w => w.WeekStart).First(), Is.EqualTo("2026-06-29"));
        Assert.That(toOnly.Weeks.Select(w => w.WeekStart).Last(), Is.EqualTo("2026-09-14"));
        Assert.That(toOnly.Weeks, Has.Count.EqualTo(12));
    }

    [TestCase("2026-13-01", null)]
    [TestCase("01-09-2026", null)]
    [TestCase(null, "2026-9-1")]
    [TestCase("2026-09-21", "2026-09-14")]   // from after to
    [TestCase("2025-09-22", "2026-09-28")]   // 54 weeks
    public async Task BadOrTooLongRange_IsAValidationError(string? from, string? to)
    {
        await Assert.ThrowsAsync<TailBiteValidationException>(() => Sut().OverviewAsync(ManagerSite, PropertyId, from, to));
    }

    [Test]
    public async Task FiftyThreeWeeks_IsAllowed()
    {
        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, "2025-09-29", "2026-09-28");
        Assert.That(overview.Weeks, Has.Count.EqualTo(53));
    }

    // ---------- heat map ----------

    // Tree: root > Stald A > Sektion 4 > Sti 309, Sti 310 ; root > Stald B > Sti 501 (a depth-2 row of its own).
    [Test]
    public async Task PenRows_RollUpIntoSectionAndBarn_RemovedLocationsCountUnderTheirLiveAncestor_TotalsMatchTheWeeklyChart()
    {
        var removedPen = await LocationAsync(SectionId, "Sti 311");
        var removedSection = await LocationAsync(StableAId, "Sektion 9");
        await SeedRegistrationAsync(Utc(9, 29, 10), false, (Pen309Id, 2, 1), (StableAId, 0, 1), (removedPen, 1, 0));
        await SeedRegistrationAsync(Utc(9, 22, 10), false, (SectionId, 1, 0), (removedSection, 1, 1));
        await SeedRegistrationAsync(Utc(9, 15, 10), false, (Pen501Id, 3, 0));
        await (await Db.TailBiteLocations.SingleAsync(l => l.Id == removedPen)).Delete(Db);
        await (await Db.TailBiteLocations.SingleAsync(l => l.Id == removedSection)).Delete(Db);
        Db.ChangeTracker.Clear();

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.Heat.Select(h => (h.LocationId, h.ParentId, h.Name, h.Depth, h.Total)), Is.EqualTo(new[]
        {
            (StableAId, (int?)RootId, "Stald A", 1, 8), (SectionId, (int?)StableAId, "Sektion 4", 2, 5),
            (StableBId, (int?)RootId, "Stald B", 1, 3), (Pen501Id, (int?)StableBId, "Sti 501", 2, 3),
        }));
        int[] Weeks(int w9, int w10, int w11) => Enumerable.Repeat(0, 9).Concat(new[] { w9, w10, w11 }).ToArray();
        Assert.That(overview.Heat[0].Weekly, Is.EqualTo(Weeks(0, 3, 5)));
        Assert.That(overview.Heat[1].Weekly, Is.EqualTo(Weeks(0, 1, 4)));
        Assert.That(overview.Heat[2].Weekly, Is.EqualTo(Weeks(3, 0, 0)));
        Assert.That(overview.Heat.All(h => h.Total == h.Weekly.Sum()), Is.True);

        var barns = overview.Heat.Where(h => h.Depth == 1).ToList();
        Assert.That(Enumerable.Range(0, 12).Select(i => barns.Sum(b => b.Weekly[i])),
            Is.EqualTo(overview.Weekly.Select(w => w.Minor + w.Severe)));
        Assert.That(overview.Weekly[^1], Is.EqualTo(new OverviewWeekCount("2026-09-28", 3, 2)));
        Assert.That(overview.Weekly[^2], Is.EqualTo(new OverviewWeekCount("2026-09-21", 2, 1)));
        Assert.That(overview.Weekly[^3], Is.EqualTo(new OverviewWeekCount("2026-09-14", 3, 0)));
    }

    [Test]
    public async Task CancelledAndImportedRows_AreNotCounted()
    {
        await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 1, 1));
        await SeedRegistrationAsync(Now.AddHours(-2), true, (Pen309Id, 5, 5));
        var (imported, _) = await SeedRegistrationAsync(Now.AddHours(-3), false);
        await new TailBiteRegistrationLocation { RegistrationId = imported.Id, LocationId = Pen310Id, MinorCount = 4, CountUnknown = true }.Create(Db);

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.Kpis.Last7, Is.EqualTo(new OverviewLast7(1, 1)));
        Assert.That(overview.Weekly[^1], Is.EqualTo(new OverviewWeekCount("2026-09-28", 1, 1)));
        Assert.That(overview.Heat.Single(h => h.LocationId == SectionId).Total, Is.EqualTo(2));
    }

    // ---------- bitten per 100 pigs ----------

    [Test]
    public async Task Per100_UsesOnlyTheBarnsWithAPigCount()
    {
        await OccupancyAsync(Pen309Id, 30, Now.AddDays(-1));
        await OccupancyAsync(Pen310Id, 40, Now.AddDays(-1));
        await OccupancyAsync(StableBId, 500, Now.AddDays(1));   // not valid yet
        await SeedRegistrationAsync(Now.AddDays(-2), false, (Pen309Id, 2, 1));
        await SeedRegistrationAsync(Now.AddDays(-1), false, (Pen501Id, 5, 0));   // a barn without a count
        await SeedRegistrationAsync(Now.AddDays(-8), false, (Pen310Id, 4, 0));   // before the last 7 days

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        // 3 bitten of 70 pigs in Stald A, 1 of the 2 barns.
        Assert.That(overview.Kpis.Per100Last7, Is.EqualTo(new OverviewPer100(4.3m, 1, 2)));
        Assert.That(overview.Kpis.Last7, Is.EqualTo(new OverviewLast7(7, 1)));
        Assert.That(overview.Heat.Select(h => (h.LocationId, h.Pigs)), Is.EqualTo(new[]
        {
            (StableAId, (int?)70), (SectionId, (int?)70), (StableBId, (int?)null), (Pen501Id, (int?)null),
        }));
    }

    [Test]
    public async Task Per100_IsNullWhenNoBarnHasAPigCount()
    {
        await SeedRegistrationAsync(Now.AddDays(-1), false, (Pen309Id, 2, 1));

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.Kpis.Per100Last7, Is.EqualTo(new OverviewPer100(null, 0, 2)));
    }

    // ---------- outbreaks and follow-ups ----------

    // 22:30 UTC on 1 October is already 2 October in Copenhagen: a follow-up dated 1 October is overdue.
    [Test]
    public async Task FollowUpsOverdue_UseTodayInCopenhagen_OpenActionsOfOpenOutbreaksOnly()
    {
        Clock.SetUtcNow(new DateTimeOffset(2026, 10, 1, 22, 30, 0, TimeSpan.Zero));
        var open = await OutbreakAsync(StableAId);
        var assessment = await AssessmentAsync(open.Id);
        await ActionAsync(assessment.Id, new DateTime(2026, 10, 1));
        await ActionAsync(assessment.Id, new DateTime(2026, 10, 2));
        await ActionAsync(assessment.Id, new DateTime(2026, 9, 20), done: true);
        await ActionAsync(assessment.Id, new DateTime(2026, 9, 21), withdrawn: true);
        var removed = await ActionAsync(assessment.Id, new DateTime(2026, 9, 10));
        await removed.Delete(Db);
        var closed = await OutbreakAsync(StableBId, closed: true);
        await ActionAsync((await AssessmentAsync(closed.Id)).Id, new DateTime(2026, 9, 1));
        Db.ChangeTracker.Clear();

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.Kpis.FollowUpsOverdue, Is.EqualTo(new OverviewFollowUpsOverdue(1, "2026-10-01")));
        Assert.That(overview.Kpis.OpenOutbreaks, Is.EqualTo(new OverviewOpenOutbreaks(1, 0)));
        var listed = overview.OpenOutbreaks.Single();
        Assert.That((listed.Summary.Id, listed.Summary.OpenActions, listed.OldestOpenFollowUp), Is.EqualTo((open.Id, 2, "2026-10-01")));
    }

    [Test]
    public async Task OutbreakClosedByACancel_IsNotCountedAsOpen()
    {
        var (reg, rowIds) = await SeedRegistrationAsync(Now.AddHours(-1), false, (Pen309Id, 3, 1));
        var cancelledAway = await OutbreakAsync(StableAId, rowIds: rowIds[0]);
        var stillOpen = await OutbreakAsync(StableBId);
        Db.ChangeTracker.Clear();
        await new TailBiteOutbreakService(Db, new TailBitePropertyLock(Db), NewAccess(), Clock, CoreHelper(),
                new TailBiteSnapshotLoader(Db), new TailBiteDecisionWriter(Db))
            .CancelRegistrationAsync(ManagerSite, reg.Id, "Registreret på forkert sti");
        Assert.That((await Db.TailBiteOutbreaks.AsNoTracking().SingleAsync(o => o.Id == cancelledAway.Id)).ClosedAt, Is.Not.Null,
            "precondition: the cancel closes the outbreak it fed");

        var overview = await Sut().OverviewAsync(ManagerSite, PropertyId, null, null);

        Assert.That(overview.OpenOutbreaks.Select(o => o.Summary.Id), Is.EqualTo(new[] { stillOpen.Id }));
        Assert.That(overview.OpenOutbreaks.Single().Summary.OpenedAt.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(overview.OpenOutbreaks.Single().OldestOpenFollowUp, Is.Null);
        Assert.That(overview.Kpis.OpenOutbreaks, Is.EqualTo(new OverviewOpenOutbreaks(1, 1)));
        Assert.That(overview.Kpis.FollowUpsOverdue, Is.EqualTo(new OverviewFollowUpsOverdue(0, null)));
        Assert.That(overview.Kpis.Last7, Is.EqualTo(new OverviewLast7(0, 0)));
    }

    // ---------- access ----------

    [Test]
    public async Task WorkerWhoIsNotAManager_MissingAndSwitchedOffProperties_AreRefusedAlike()
    {
        await SeedWorkerAsync(WorkerSite);
        await AssertRefusedAlike(
            () => Sut().OverviewAsync(ManagerSite, int.MaxValue, null, null),
            () => Sut().OverviewAsync(WorkerSite, PropertyId, null, null));

        var tailBite = await Db.TailBiteProperties.SingleAsync(t => t.PropertyId == PropertyId);
        tailBite.Enabled = false;
        await tailBite.Update(Db);
        await AssertRefused(() => Sut().OverviewAsync(ManagerSite, PropertyId, null, null));
    }
}
