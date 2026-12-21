#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using Microting.eForm.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

internal interface IControlReportReader
{
    /// <summary>One property's control report data for the period, in the report's language.</summary>
    Task<ControlReportData> ReadAsync(ControlReportScope scope, int propertyId, Language language, DateTime from,
        DateTime to, DateTime today, CancellationToken ct);
}
