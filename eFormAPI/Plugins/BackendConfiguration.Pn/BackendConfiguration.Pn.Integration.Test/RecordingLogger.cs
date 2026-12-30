// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Integration.Test;

using Microsoft.Extensions.Logging;

/// <summary>
/// Minimal recording <see cref="ILogger{T}"/>: stores every entry as
/// <c>(LogLevel, formatted message)</c> so a test can assert on what a
/// service actually logged, rather than just that it did not throw.
/// Unlike <see cref="TestContextLogger{T}"/> (which exists so a logger is
/// never the reason a test fails), this one exists PURELY to be asserted on
/// — a formatter that throws is allowed to fail the test, since that would
/// mean the production log call itself is broken.
/// </summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = new();

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception)));
    }
}
