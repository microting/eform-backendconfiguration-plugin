#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Sentry;

/// <summary>
/// The plugin's wiring of the notification send log (base package): how the
/// singleton writer is built, where its failures are reported, and how a sender
/// starts a dispatch. Logging is diagnostics on top of a push - it must never
/// delay a send or the request that triggered it, and never fail one.
/// </summary>
public static class NotificationSendLogging
{
    /// <summary>
    /// The singleton registered in DI. The inner log owns its own short-lived
    /// contexts (NotificationLogContextFactory, tight timeouts), never the
    /// request's pooled DbContext, so a log write cannot commit or disturb a
    /// sender's unit of work and can outlive the request.
    /// </summary>
    public static NotificationSendLogWriter CreateWriter(string connectionString) =>
        new(new NotificationSendLog(new NotificationLogContextFactory(connectionString), ReportError), ReportError);

    /// <summary>
    /// Where send-log failures go. No ILogger exists where the singleton is built,
    /// so it follows the plugin's other background paths: console and Sentry. The
    /// message never carries a device token.
    /// </summary>
    internal static void ReportError(Exception? exception, string message)
    {
        if (exception == null)
        {
            Console.WriteLine($"warn: NotificationSendLog: {message}");
            SentrySdk.CaptureMessage($"NotificationSendLog: {message}", SentryLevel.Warning);
            return;
        }

        Console.WriteLine($"warn: NotificationSendLog: {message} ({exception.GetType().Name})");
        SentrySdk.CaptureException(exception);
    }

    /// <summary>
    /// A builder for one send, or null when nothing is to be logged (no writer
    /// registered, or the caller named no subject).
    /// </summary>
    internal static NotificationDispatchBuilder? BeginDispatch(
        this NotificationSendLogWriter? log, NotificationDispatchSubject? subject, int deviceCount) =>
        log != null && subject != null ? new NotificationDispatchBuilder(subject, deviceCount) : null;
}

/// <summary>
/// Hands dispatches to the send log without waiting for the write. At most
/// <c>maxConcurrentWrites</c> writes are in flight; beyond that a dispatch is
/// dropped and counted, and the drops are reported at most once a minute. A
/// sender must not touch a builder after handing it over (the log snapshots it
/// before its first await).
/// </summary>
public sealed class NotificationSendLogWriter
{
    public const int DefaultMaxConcurrentWrites = 4;
    internal static readonly TimeSpan DropReportInterval = TimeSpan.FromMinutes(1);

    private readonly INotificationSendLog _log;
    private readonly Action<Exception?, string> _reportError;
    private readonly SemaphoreSlim _slots;
    private long _dropped;
    private long _nextDropReportTicks = long.MinValue;
    private int _inFlight;

    public NotificationSendLogWriter(
        INotificationSendLog log,
        Action<Exception?, string> reportError,
        int maxConcurrentWrites = DefaultMaxConcurrentWrites)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
        _slots = new SemaphoreSlim(Math.Max(1, maxConcurrentWrites));
    }

    /// <summary>Starts the write and returns at once. Never throws; null is ignored.</summary>
    public void Record(NotificationDispatchBuilder? dispatch)
    {
        if (dispatch == null)
        {
            return;
        }

        if (!_slots.Wait(0))
        {
            Interlocked.Increment(ref _dropped);
            ReportDropsIfDue();
            return;
        }

        Interlocked.Increment(ref _inFlight);
        Task write;
        try
        {
            write = _log.RecordAsync(dispatch, CancellationToken.None) ?? Task.CompletedTask;
        }
        catch (Exception ex)
        {
            write = Task.FromException(ex);
        }

        write.ContinueWith(t =>
        {
            _slots.Release();
            if (t.IsFaulted)
            {
                Report(t.Exception!.GetBaseException(), "record failed");
            }

            Interlocked.Decrement(ref _inFlight);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>For tests: waits (bounded poll) until no write is in flight.</summary>
    internal async Task WhenIdleAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (Volatile.Read(ref _inFlight) > 0)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The notification send log still has writes in flight.");
            }

            await Task.Delay(10);
        }
    }

    private void ReportDropsIfDue()
    {
        var now = Environment.TickCount64;
        var due = Interlocked.Read(ref _nextDropReportTicks);
        var next = now + (long)DropReportInterval.TotalMilliseconds;
        if (now < due || Interlocked.CompareExchange(ref _nextDropReportTicks, next, due) != due)
        {
            return;
        }

        Report(null, $"send log saturated, {Interlocked.Exchange(ref _dropped, 0)} dispatches dropped");
    }

    private void Report(Exception? exception, string message)
    {
        try
        {
            _reportError(exception, message);
        }
        catch
        {
            // The error hook must not break a sender either.
        }
    }
}
