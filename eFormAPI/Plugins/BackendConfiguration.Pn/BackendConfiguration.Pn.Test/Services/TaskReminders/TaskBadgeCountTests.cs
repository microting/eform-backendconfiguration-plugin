#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.TaskReminders;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.TaskReminders;

/// <summary>
/// The app-icon badge count of one worker on one property, from the two lists the app shows:
/// the task tracker (overdue) and the worker's list of today. The same rule as the app's
/// <c>TaskListModel</c>: open overdue rows plus open rows of today, each (id, date) once.
/// </summary>
[TestFixture]
public class TaskBadgeCountTests
{
    private const string Today = "2026-11-30";

    private static CalendarTaskResponseModel Row(int id, string date, bool completed = false, bool expired = false,
        bool status = true) =>
        new() { Id = id, TaskDate = date, Completed = completed, TaskIsExpired = expired, Status = status };

    private static int Count(IEnumerable<CalendarTaskResponseModel> tracker, IEnumerable<CalendarTaskResponseModel> today) =>
        TaskBadgeCount.Count(tracker, today, Today);

    [Test]
    public void OverdueAndToday_AreBothCounted()
    {
        Assert.That(Count([Row(1, "2026-11-28", expired: true)], [Row(2, Today)]), Is.EqualTo(2));
    }

    [Test]
    public void TrackerRowsThatAreNotExpired_AreNotCounted()
    {
        // The tracker lists every occurrence (also today's and future ones); only expired ones are overdue.
        Assert.That(Count([Row(1, Today), Row(2, "2026-12-02")], []), Is.Zero);
    }

    [Test]
    public void UpcomingRows_AreNotCounted()
    {
        Assert.That(Count([], [Row(1, "2026-12-01"), Row(2, "2026-12-02")]), Is.Zero);
    }

    [Test]
    public void CompletedRows_AreNotCounted_InEitherList()
    {
        Assert.That(Count([Row(1, "2026-11-28", completed: true, expired: true)], [Row(2, Today, completed: true)]),
            Is.Zero);
    }

    [Test]
    public void AnInactiveRowOfToday_IsNotCounted_ButAnOverdueRowOfAnInactiveTaskIs()
    {
        // Status filters the worker's list only (IsOnWorkerList); the tracker does not filter it,
        // and the app counts every open expired tracker row.
        Assert.That(Count([Row(1, "2026-11-28", expired: true, status: false)], [Row(2, Today, status: false)]),
            Is.EqualTo(1));
    }

    [Test]
    public void ARowInBothLists_IsCountedOnce()
    {
        // A retracted case of today is expired, so it is in the tracker and in today's list.
        Assert.That(Count([Row(1, Today, expired: true)], [Row(1, Today)]), Is.EqualTo(1));
    }

    [Test]
    public void DuplicateRowsWithinAList_AreCountedOnce_ButOtherDatesOfTheSameTaskAreNot()
    {
        Assert.That(Count(
                [Row(1, "2026-11-27", expired: true), Row(1, "2026-11-27", expired: true), Row(1, "2026-11-28", expired: true)],
                [Row(2, Today), Row(2, Today)]),
            Is.EqualTo(3));
    }

    [Test]
    public void NoRows_CountZero()
    {
        Assert.That(Count([], []), Is.Zero);
    }
}
