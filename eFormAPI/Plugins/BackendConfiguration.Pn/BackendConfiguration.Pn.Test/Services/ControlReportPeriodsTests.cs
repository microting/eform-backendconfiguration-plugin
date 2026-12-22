#nullable enable
using System;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>The control report's periods (p4s5) and the monthly update's calendar (p4s6).</summary>
[TestFixture]
public class ControlReportPeriodsTests
{
    private static readonly DateTime Today = new(2026, 6, 15);

    private static DateTime D(int year, int month, int day) => new(year, month, day);

    private static (DateTime, DateTime) Resolve(ControlReportPeriodKind kind, int? year = null, DateTime? from = null,
        DateTime? to = null) => ControlReportPeriods.Resolve(kind, year, from, to, Today);

    private static void AssertRefused(Func<(DateTime, DateTime)> call)
    {
        ComplianceRequestException? refused = null;
        try
        {
            call();
        }
        catch (ComplianceRequestException e)
        {
            refused = e;
        }

        Assert.That(refused, Is.Not.Null, "the period was accepted");
        Assert.That((refused!.StatusCode, refused.ErrorKeys.Single()), Is.EqualTo((400, "ComplianceStatusInvalidPeriod")));
    }

    [Test]
    public void Resolve_YearToDate_CalendarYear_Free()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Resolve(ControlReportPeriodKind.YearToDate), Is.EqualTo((D(2026, 1, 1), Today)));
            // A time of day on "today" is dropped: the period is in days.
            Assert.That(ControlReportPeriods.Resolve(ControlReportPeriodKind.YearToDate, null, null, null,
                Today.AddHours(23)), Is.EqualTo((D(2026, 1, 1), Today)));
            Assert.That(Resolve(ControlReportPeriodKind.CalendarYear, 2025), Is.EqualTo((D(2025, 1, 1), D(2025, 12, 31))));
            // The current calendar year runs to 31 Dec; the reader is the one that stops at today.
            Assert.That(Resolve(ControlReportPeriodKind.CalendarYear, 2026), Is.EqualTo((D(2026, 1, 1), D(2026, 12, 31))));
            Assert.That(Resolve(ControlReportPeriodKind.CalendarYear, 2000), Is.EqualTo((D(2000, 1, 1), D(2000, 12, 31))));
            Assert.That(Resolve(ControlReportPeriodKind.Free, from: D(2026, 3, 1).AddHours(5), to: D(2026, 5, 31)),
                Is.EqualTo((D(2026, 3, 1), D(2026, 5, 31))));
            Assert.That(Resolve(ControlReportPeriodKind.Free, from: D(2026, 3, 1), to: D(2026, 3, 1)),
                Is.EqualTo((D(2026, 3, 1), D(2026, 3, 1))), "a single day");
            Assert.That(Resolve(ControlReportPeriodKind.Free, from: D(2000, 1, 1), to: D(2027, 1, 1)),
                Is.EqualTo((D(2000, 1, 1), D(2027, 1, 1))), "a Free period may end after today");
        });
    }

    [Test]
    public void Resolve_FreeFromAfterTo_Refused()
    {
        AssertRefused(() => Resolve(ControlReportPeriodKind.Free, from: D(2026, 3, 2), to: D(2026, 3, 1)));
        AssertRefused(() => Resolve(ControlReportPeriodKind.Free, from: D(1999, 12, 31), to: D(2026, 3, 1)));
        AssertRefused(() => Resolve(ControlReportPeriodKind.Free, from: Today.AddDays(1), to: Today.AddDays(5)));
        AssertRefused(() => Resolve(ControlReportPeriodKind.Free, from: null, to: D(2026, 3, 1)));
        AssertRefused(() => Resolve(ControlReportPeriodKind.Free, from: D(2026, 3, 1), to: null));
        AssertRefused(() => Resolve(ControlReportPeriodKind.CalendarYear, 1999));
        AssertRefused(() => Resolve(ControlReportPeriodKind.CalendarYear, 2027));
        AssertRefused(() => Resolve(ControlReportPeriodKind.CalendarYear));
        AssertRefused(() => Resolve((ControlReportPeriodKind)0));
    }

    [Test]
    public void MayAutoUpdate_OnlyYearToDateAndCurrentCalendarYear()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ControlReportPeriods.MayAutoUpdate(ControlReportPeriodKind.YearToDate, null, Today), Is.True);
            Assert.That(ControlReportPeriods.MayAutoUpdate(ControlReportPeriodKind.CalendarYear, 2026, Today), Is.True);
            Assert.That(ControlReportPeriods.MayAutoUpdate(ControlReportPeriodKind.CalendarYear, 2025, Today), Is.False);
            Assert.That(ControlReportPeriods.MayAutoUpdate(ControlReportPeriodKind.CalendarYear, null, Today), Is.False);
            Assert.That(ControlReportPeriods.MayAutoUpdate(ControlReportPeriodKind.Free, 2026, Today), Is.False);
        });
    }

    [Test]
    public void CutOff_IsEndOfLastMonth_JanuaryGivesDecember()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ControlReportPeriods.CutOff(D(2026, 6, 15)), Is.EqualTo(D(2026, 5, 31)));
            Assert.That(ControlReportPeriods.CutOff(D(2026, 3, 1)), Is.EqualTo(D(2026, 2, 28)));
            Assert.That(ControlReportPeriods.CutOff(D(2028, 3, 31)), Is.EqualTo(D(2028, 2, 29)));
            Assert.That(ControlReportPeriods.CutOff(D(2027, 1, 1)), Is.EqualTo(D(2026, 12, 31)));
        });
    }

    [Test]
    public void NextRunOn_IsFirstOfNextMonth()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ControlReportPeriods.NextRunOn(D(2026, 6, 15)), Is.EqualTo(D(2026, 7, 1)));
            Assert.That(ControlReportPeriods.NextRunOn(D(2026, 6, 1)), Is.EqualTo(D(2026, 7, 1)));
            Assert.That(ControlReportPeriods.NextRunOn(D(2026, 12, 31)), Is.EqualTo(D(2027, 1, 1)));
        });
    }

    [Test]
    public void IsDue_From0200CopenhagenOnTheFirst()
    {
        var first = D(2027, 1, 1);
        Assert.Multiple(() =>
        {
            Assert.That(ControlReportPeriods.IsDue(first, first.AddHours(1).AddMinutes(59)), Is.False, "01:59");
            Assert.That(ControlReportPeriods.IsDue(first, first.AddHours(2)), Is.True, "02:00");
            Assert.That(ControlReportPeriods.IsDue(first, first.AddDays(3)), Is.True, "a later day");
            Assert.That(ControlReportPeriods.IsDue(first, first.AddDays(-1).AddHours(23)), Is.False, "the day before");

            // 00:30 UTC on the 1st in winter is 01:30 in Copenhagen: not yet due. 01:00 UTC is 02:00 there.
            var winterUtc = new DateTime(2027, 1, 1, 0, 30, 0, DateTimeKind.Utc);
            Assert.That(ComplianceFutureTaskGuard.CopenhagenTimeOf(winterUtc), Is.EqualTo(first.AddHours(1).AddMinutes(30)));
            Assert.That(ControlReportPeriods.IsDue(first, ComplianceFutureTaskGuard.CopenhagenTimeOf(winterUtc)),
                Is.False);
            Assert.That(ControlReportPeriods.IsDue(first,
                ComplianceFutureTaskGuard.CopenhagenTimeOf(winterUtc.AddMinutes(30))), Is.True);
        });
    }
}

/// <summary>The zip of an interactive render: names that coincide get " (2)", " (3)" before the extension.</summary>
[TestFixture]
public class ControlReportZipNamesTests
{
    [Test]
    public void UniqueNames_CoincidingNamesNumbered()
    {
        var names = ControlReportService.UniqueNames(
        [
            "Kontrolrapport Sæt – Gård – 2026.pdf", "Kontrolrapport Sæt – CHR 1 – 2026.pdf",
            "Kontrolrapport Sæt – Gård – 2026.pdf", "kontrolrapport sæt – gård – 2026.pdf"
        ]).ToList();

        Assert.That(names, Is.EqualTo(new[]
        {
            "Kontrolrapport Sæt – Gård – 2026.pdf", "Kontrolrapport Sæt – CHR 1 – 2026.pdf",
            "Kontrolrapport Sæt – Gård – 2026 (2).pdf", "kontrolrapport sæt – gård – 2026 (3).pdf"
        }));
    }
}
