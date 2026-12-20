namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>
/// The label of a date outside weeks 1-4 (<see cref="OutsideDateLabel"/>) is a pure function of the date and its
/// anchor, so it can be shown to give the same text whatever day "week 1" falls on. No database.
/// </summary>
[TestFixture]
public class OutsideDateLabelTests
{
    private static DateTime D(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void StartOnThe31st_ClampsToTheLastDay()
    {
        var start = D(2027, 1, 31);
        Assert.That(OutsideDateLabel.For(D(2027, 1, 31), start, "start"), Is.EqualTo("start +0m same day"));
        Assert.That(OutsideDateLabel.For(D(2027, 2, 28), start, "start"), Is.EqualTo("start +1m last day"));
        Assert.That(OutsideDateLabel.For(D(2027, 3, 31), start, "start"), Is.EqualTo("start +2m same day"));
        Assert.That(OutsideDateLabel.For(D(2027, 4, 30), start, "start"), Is.EqualTo("start +3m last day"));
        Assert.That(OutsideDateLabel.For(D(2028, 1, 31), start, "start"), Is.EqualTo("start +12m same day"));
        Assert.That(OutsideDateLabel.For(D(2027, 3, 1), start, "start"), Is.EqualTo("start +2m -30d"));
    }

    [Test]
    public void StartOnTheLeapDay_ClampsInOrdinaryYears()
    {
        var start = D(2028, 2, 29);
        Assert.That(OutsideDateLabel.For(D(2029, 2, 28), start, "start"), Is.EqualTo("start +12m last day"));
        Assert.That(OutsideDateLabel.For(D(2032, 2, 29), start, "start"), Is.EqualTo("start +48m same day"));
        Assert.That(OutsideDateLabel.For(D(2028, 3, 29), start, "start"), Is.EqualTo("start +1m same day"));
        Assert.That(OutsideDateLabel.For(D(2029, 3, 1), start, "start"), Is.EqualTo("start +13m -28d"));
    }

    [Test]
    public void OrdinaryStart_CountsDaysFromTheSameDayNumber()
    {
        var start = D(2027, 6, 15);
        Assert.That(OutsideDateLabel.For(D(2028, 6, 15), start, "start"), Is.EqualTo("start +12m same day"));
        Assert.That(OutsideDateLabel.For(D(2027, 7, 16), start, "start"), Is.EqualTo("start +1m +1d"));
        Assert.That(OutsideDateLabel.For(D(2027, 7, 14), start, "start"), Is.EqualTo("start +1m -1d"));
        Assert.That(OutsideDateLabel.For(D(2027, 5, 15), start, "start"), Is.EqualTo("start -1m same day"));
        Assert.That(OutsideDateLabel.For(new DateTime(2027, 7, 15, 9, 30, 0, DateTimeKind.Utc), start, "start"),
            Is.EqualTo("start +1m same day 09:30:00"));
    }

    /// <summary>
    /// Week 1 moves with the run day. Whatever Monday it starts on, around a month end or a year end, the yearly
    /// task that starts on its Tuesday and the day a year and a day later get the same labels.
    /// </summary>
    [Test]
    public void LabelsDoNotDependOnWhereWeekOneFalls()
    {
        var labels = new HashSet<string>();
        for (var monday = D(2027, 1, 24); monday <= D(2027, 3, 7); monday = monday.AddDays(7))
        {
            var start = monday.AddDays(1);
            labels.Add(OutsideDateLabel.For(new DateTime(start.Year + 1, start.Month, start.Day, 0, 0, 0, DateTimeKind.Utc),
                start, "start") + " | " + OutsideDateLabel.For(
                new DateTime(start.Year + 3, start.Month, start.Day, 0, 0, 0, DateTimeKind.Utc), start, "start"));
        }

        Assert.That(labels, Is.EquivalentTo(new[] { "start +12m same day | start +36m same day" }));
    }
}

/// <summary>
/// What <see cref="DateNamer"/> writes for day numbers, weekdays and lists of upcoming dates, shown for every "today"
/// of a year and a half. No database.
/// </summary>
[TestFixture]
public class DateNamerTests
{
    private static DateTime D(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void DayAndWeekdayNumbers_AreWrittenAsTheirRelationToTheStart()
    {
        Assert.That(DateNamer.DayOfMonth(17, D(2027, 3, 17)), Is.EqualTo("start day"));
        Assert.That(DateNamer.DayOfMonth(18, D(2027, 3, 17)), Is.EqualTo("start day +1"));
        Assert.That(DateNamer.DayOfMonth(1, D(2027, 3, 31)), Is.EqualTo("start day -30"));
        // 2027-03-16 is a Tuesday.
        Assert.That(DateNamer.Weekday(2, D(2027, 3, 16)), Is.EqualTo("start weekday"));
        Assert.That(DateNamer.Weekday(0, D(2027, 3, 16)), Is.EqualTo("start weekday +5"));
        Assert.That(DateNamer.Weekday((int)DayOfWeek.Monday, D(2027, 3, 16)), Is.EqualTo("start weekday +6"));
    }

    /// <summary>The next three occurrences of a day-15 rule, counted from yesterday, for every "today" in 18 months.</summary>
    [Test]
    public void MonthlyListOnThe15th_IsTheSameWhateverTodayIs()
    {
        var start = D(2026, 6, 15);
        var written = new HashSet<string>();
        for (var today = D(2026, 12, 1); today < D(2028, 6, 1); today = today.AddDays(1))
        {
            var from = today.AddDays(-1);
            var first = new DateTime(from.Year, from.Month, 15, 0, 0, 0, DateTimeKind.Utc);
            if (first < from) first = first.AddMonths(1);
            var dates = new[] { first, first.AddMonths(1), first.AddMonths(2) };
            written.Add(string.Join(" | ", DateNamer.Upcoming(dates, start).Select(x => x!.ToString())));
        }

        Assert.That(written, Is.EquivalentTo(new[] { "first: start day | +1m same day | +1m same day" }));
    }

    /// <summary>A yearly rule: the first date is a year or two on, depending on today; the text is not.</summary>
    [Test]
    public void YearlyList_IsTheSameWhateverTodayIs()
    {
        var start = D(2026, 3, 17);
        var written = new HashSet<string>();
        for (var today = D(2026, 12, 1); today < D(2029, 1, 1); today = today.AddDays(1))
        {
            var year = today.AddDays(-1) <= D(today.Year, 3, 17) ? today.Year : today.Year + 1;
            var dates = new[] { D(year, 3, 17), D(year + 1, 3, 17), D(year + 2, 3, 17) };
            written.Add(string.Join(" | ", DateNamer.Upcoming(dates, start).Select(x => x!.ToString())));
        }

        Assert.That(written, Is.EquivalentTo(new[] { "first: start day | +12m same day | +12m same day" }));
    }

    [Test]
    public void ADateThatIsTheStart_IsCalledStart()
    {
        var namer = new DateNamer(new StableNames(), D(2027, 1, 4));
        Assert.That(namer.Date(D(2026, 11, 15), D(2026, 11, 15), "x"), Is.EqualTo("start"));
        Assert.That(namer.Date(D(2026, 12, 15), D(2026, 11, 15), "x"), Is.EqualTo("start +1m same day"));
        Assert.That(namer.Date(D(2026, 12, 15), null, "x"), Is.EqualTo("Mon w1 -1m +11d"));
    }
}

/// <summary>
/// Where the slurry-tank rule of <see cref="ControlSetsBaselineRecordingTests"/> falls against the recorded windows,
/// for every Monday that week 1 can start on in ten years (week 1 comes from the wall clock). Its dates are the 15th
/// of every <see cref="ControlSetsBaselineRecordingTests.SlurryEveryMonths"/>th month from its start, as the week
/// view's month branch emits them. No database.
/// </summary>
[TestFixture]
public class SlurrySceneTests
{
    private static bool IsSlurryDate(DateTime day, DateTime start) =>
        day >= start && day.Day == start.Day
        && ((day.Year - start.Year) * 12 + day.Month - start.Month) % ControlSetsBaselineRecordingTests.SlurryEveryMonths == 0;

    [Test]
    public void TheSlurryRule_IsNeverInWeeksOneToFour_AndAlwaysAtTheCentreOfItsOwnWindow()
    {
        var reach = ControlSetsBaselineRecordingTests.SlurryWindowReach;
        var mondays = 0;
        for (var monday = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
             monday < new DateTime(2036, 1, 1, 0, 0, 0, DateTimeKind.Utc);
             monday = monday.AddDays(7))
        {
            var start = ControlSetsBaselineRecordingTests.SlurryStartFor(monday);
            Assert.That(start.Day, Is.LessThanOrEqualTo(28), $"week 1 on {monday:yyyy-MM-dd}: the day can clamp");
            Assert.That(start.AddDays(reach), Is.LessThan(monday),
                $"week 1 on {monday:yyyy-MM-dd}: the slurry window overlaps weeks 1-4, whose names would vary");

            var inWeeks = Enumerable.Range(0, 28).Select(x => monday.AddDays(x)).Where(x => IsSlurryDate(x, start));
            Assert.That(inWeeks, Is.Empty, $"week 1 on {monday:yyyy-MM-dd}");

            var inWindow = Enumerable.Range(-reach, 2 * reach + 1).Select(x => start.AddDays(x))
                .Where(x => IsSlurryDate(x, start));
            Assert.That(inWindow, Is.EqualTo(new[] { start }), $"week 1 on {monday:yyyy-MM-dd}");
            mondays++;
        }

        Assert.That(mondays, Is.EqualTo(522));
    }
}
