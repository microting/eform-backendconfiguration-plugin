#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The monthly update of saved control reports: every live report with auto-update on whose next run is due brings
/// its archive files up to the end of last month, in place. The module switch is read first; while it is off nothing
/// else is read or written.
/// </summary>
internal interface IControlReportMonthlyRun
{
    /// <summary>Runs the reports due at <paramref name="utcNow"/>; returns how many it ran (claimed).</summary>
    Task<int> RunDueAsync(DateTime utcNow, CancellationToken ct);
}
