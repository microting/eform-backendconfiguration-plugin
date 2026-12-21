#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;

/// <summary>
/// The control round read of the report service behind an internal interface, so the readers of the Status tab and of
/// the control reports do not depend on the concrete class.
/// </summary>
internal interface IControlRoundReader
{
    Task<IReadOnlyList<ControlRound>> ReadControlRoundsAsync(IReadOnlyCollection<int> planningIds,
        IReadOnlyCollection<int> propertyIds, DateTime from, DateTime to, DateTime today, CancellationToken ct = default);
}
