#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLogbooks;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

/// <summary>Program's logbooks (L3): the live Logbook templates and on which properties each is placed.</summary>
public interface ILogbookPlacementService
{
    /// <summary>The live Logbook templates, by name, with their placements and submitted entries.</summary>
    Task<OperationDataResult<List<LogbookListItemModel>>> ListAsync(CancellationToken ct = default);

    /// <summary>Every live property with whether the logbook is on it. 404 unless the template is a live Logbook.</summary>
    Task<OperationDataResult<List<LogbookPlacementModel>>> GetPlacementsAsync(int templateId,
        CancellationToken ct = default);

    /// <summary>
    /// Places the logbook on exactly these properties, all or nothing: the ticked rows are revived or created, the
    /// others soft-deleted, in one transaction. An unknown or removed property answers 400 and nothing is written;
    /// 404 unless the template is a live Logbook. Answers the new list.
    /// </summary>
    Task<OperationDataResult<List<LogbookPlacementModel>>> SetPlacementsAsync(int templateId,
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default);
}
