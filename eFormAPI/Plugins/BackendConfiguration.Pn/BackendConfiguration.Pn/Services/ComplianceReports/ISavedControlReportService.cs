#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// Control reports saved to the archive (p4s6): one archive PDF per property, and optionally a monthly update of it.
/// Every call answers 404 while the module is off; a refusal is a <see cref="ComplianceTemplates.ComplianceRequestException"/>.
/// </summary>
public interface ISavedControlReportService
{
    /// <summary>The live saved reports, newest first, each with its files by property name and year.</summary>
    Task<OperationDataResult<List<SavedControlReportModel>>> ListAsync(CancellationToken ct = default);

    /// <summary>
    /// Validates the report as a render does, without the 50-property cap, plus the archive folder (writable for the
    /// caller) and auto-update (only YearToDate and the current calendar year). Then saves the report and archives
    /// one PDF per property. A failure after some properties were archived keeps those files and answers 400.
    /// </summary>
    Task<OperationDataResult<SavedControlReportModel>> SaveAsync(SaveControlReportModel model,
        CancellationToken ct = default);

    /// <summary>On: the next update is the 1st of next month (409 for a stopped report or a fixed period). Off: no next update.</summary>
    Task<OperationResult> SetAutoUpdateAsync(int id, bool on, CancellationToken ct = default);

    /// <summary>Removes the saved report only: its archive files and file rows stay.</summary>
    Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default);
}
