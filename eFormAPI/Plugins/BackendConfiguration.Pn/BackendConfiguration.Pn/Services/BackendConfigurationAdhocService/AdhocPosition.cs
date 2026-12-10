#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Where a worker completed a task (WS-T S4): sent by the app only when the worker switched "location on completion"
/// on; stored on the Completed event. <paramref name="CapturedAtUtc"/> goes into the event payload.
/// </summary>
public sealed record AdhocPosition(double Latitude, double Longitude, double AccuracyMeters, DateTime? CapturedAtUtc)
{
    /// <summary>False for an out-of-range or non-finite value; such a position is dropped and the completion stands.</summary>
    public bool IsValid =>
        double.IsFinite(Latitude) && double.IsFinite(Longitude) && double.IsFinite(AccuracyMeters)
        && Math.Abs(Latitude) <= 90 && Math.Abs(Longitude) <= 180 && AccuracyMeters >= 0;
}
