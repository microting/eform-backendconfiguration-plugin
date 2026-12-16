#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The send log writer must never delay a send: a write that hangs holds a slot, not the sender, and beyond the
/// slot limit dispatches are dropped and reported once.
/// </summary>
[TestFixture]
public class NotificationSendLogWriterTests
{
    private sealed class BlockingLog : INotificationSendLog
    {
        public readonly TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;

        public Task RecordAsync(NotificationDispatchBuilder dispatch, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Gate.Task;
        }
    }

    private static NotificationDispatchBuilder Dispatch(int site) =>
        new(new NotificationDispatchSubject(NotificationDispatchKind.TailBiteOutbreak, NotificationSender.PluginHost,
            "halebid", site), 1);

    [Test]
    public async Task Record_WithAHangingLog_ReturnsAtOnce_AndDropsBeyondTheLimitWithOneReport()
    {
        var inner = new BlockingLog();
        var reports = new List<(Exception? Error, string Message)>();
        var writer = new NotificationSendLogWriter(inner, (e, m) => reports.Add((e, m)), maxConcurrentWrites: 2);

        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 5; i++)
        {
            writer.Record(Dispatch(i));
        }

        clock.Stop();

        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "Record must not wait for the write");
        Assert.That(inner.Calls, Is.EqualTo(2), "only two writes may be in flight");
        Assert.That(reports, Has.Count.EqualTo(1), "drops are reported at most once a minute");
        Assert.That(reports[0].Error, Is.Null);
        Assert.That(reports[0].Message, Does.Contain("saturated"));

        inner.Gate.SetResult();
        await writer.WhenIdleAsync(TimeSpan.FromSeconds(5));

        writer.Record(Dispatch(9));
        Assert.That(inner.Calls, Is.EqualTo(3), "slots are released once the writes finish");
        Assert.That(reports, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Record_WhenTheLogFaults_ReportsAndReleasesTheSlot()
    {
        var reports = new List<string>();
        var faulting = new FaultingLog();
        var writer = new NotificationSendLogWriter(faulting, (_, m) => reports.Add(m), maxConcurrentWrites: 1);

        writer.Record(Dispatch(1));
        await writer.WhenIdleAsync(TimeSpan.FromSeconds(5));
        writer.Record(Dispatch(2));
        await writer.WhenIdleAsync(TimeSpan.FromSeconds(5));

        Assert.That(faulting.Calls, Is.EqualTo(2));
        Assert.That(reports, Has.Count.EqualTo(2));
    }

    private sealed class FaultingLog : INotificationSendLog
    {
        public int Calls;

        public Task RecordAsync(NotificationDispatchBuilder dispatch, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("log is down");
        }
    }
}
