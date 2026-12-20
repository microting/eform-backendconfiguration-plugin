#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>
/// The Status tab (p4s3): how far each control set has come in a period, down to the single round. The client
/// resolves the period presets to dates; a period runs from <c>from</c> to <c>to</c>, both days included. Every call
/// answers 404 while the module is off and 400 "Vælg en gyldig periode" for a period that ends before it starts or
/// starts before 2000.
/// </summary>
public interface IComplianceStatusService
{
    /// <summary>Every live set, locked first, then by name.</summary>
    Task<OperationDataResult<List<ControlStatusSetRowModel>>> ListAsync(DateTime from, DateTime to,
        CancellationToken ct = default);

    /// <summary>One set: property, group, area and control.</summary>
    Task<OperationDataResult<ControlStatusSetModel>> GetSetAsync(int setId, DateTime from, DateTime to,
        CancellationToken ct = default);

    /// <summary>One control (its current Main link) with its rounds, newest first.</summary>
    Task<OperationDataResult<ControlRoundsModel>> GetRoundsAsync(int linkId, DateTime from, DateTime to,
        CancellationToken ct = default);
}
