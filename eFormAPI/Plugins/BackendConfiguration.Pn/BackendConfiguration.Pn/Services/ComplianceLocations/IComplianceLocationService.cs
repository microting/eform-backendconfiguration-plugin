#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceLocations;

/// <summary>
/// Closes every live control on one place (Task 10's close action) and returns the ids of the links it closed. A
/// control is closed, never deleted. Registered by Task 10; until then deleting a place with live controls fails.
/// </summary>
public delegate Task<IReadOnlyList<int>> CloseLinksAtLocation(int propertyLocationId);

/// <summary>
/// The shared places of a property (stables, rooms, outdoor areas) as "Compliance (ny)" uses them: only places with a
/// live Compliance row in <c>PropertyLocationModules</c> are listed, edited or deleted. Refusals are thrown as
/// <see cref="ComplianceTemplates.ComplianceRequestException"/>.
/// </summary>
public interface IComplianceLocationService
{
    Task<OperationDataResult<List<PropertyLocationModel>>> GetTreeAsync(int propertyId, CancellationToken ct = default);

    /// <summary>Creates the place with its Compliance row and returns its id; it is placed last among its siblings.</summary>
    Task<OperationDataResult<int>> CreateAsync(int propertyId, PropertyLocationCreateModel model,
        CancellationToken ct = default);

    Task<OperationResult> UpdateAsync(int id, PropertyLocationUpdateModel model, CancellationToken ct = default);

    /// <summary>
    /// Soft delete of the place and its places below: their Compliance rows go, and a place no other module uses goes
    /// too. A place with live controls is refused (409) unless <paramref name="closeControls"/>, which closes them.
    /// </summary>
    Task<OperationResult> DeleteAsync(int id, bool closeControls, CancellationToken ct = default);

    /// <summary>Names of the property's live slurry tanks (Type2 area rules) that are no outdoor place yet.</summary>
    Task<OperationDataResult<List<string>>> GetTankNamesAsync(int propertyId, CancellationToken ct = default);

    /// <summary>Makes an outdoor place at the top of the tree for each offered tank name; returns how many.</summary>
    Task<OperationDataResult<int>> ImportTanksAsync(int propertyId, List<string> names, CancellationToken ct = default);
}
