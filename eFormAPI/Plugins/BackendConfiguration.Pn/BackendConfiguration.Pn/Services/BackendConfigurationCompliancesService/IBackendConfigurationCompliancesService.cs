// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Controllers;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;

namespace BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;

using BackendConfiguration.Pn.Infrastructure.Models.Compliances.Index;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using System.Threading.Tasks;

public interface IBackendConfigurationCompliancesService
{
    Task<OperationDataResult<Paged<CompliancesModel>>> Index(CompliancesRequestModel request);
    Task<OperationDataResult<int>> ComplianceStatus(int propertyId);
    Task<OperationDataResult<ReplyElement>> Read(int id);
    /// <param name="source">#1300: <c>"compliance"</c> when a compliance page calls; it adds
    /// the future-task block. Any other value (or none) leaves behaviour unchanged.</param>
    Task<OperationResult> Update(ReplyRequest model, string source = null);
    /// <param name="source">#1300: <c>"compliance"</c> when Detaljer calls; it adds the
    /// future-task block. The calendar sends none and keeps its early completion.</param>
    Task<OperationResult> UpdateFromCalendar(ReplyRequest model, string source = null);
    Task<OperationResult> Delete(int id);
    Task<OperationDataResult<CompliancesStatsModel>> Stats();
}