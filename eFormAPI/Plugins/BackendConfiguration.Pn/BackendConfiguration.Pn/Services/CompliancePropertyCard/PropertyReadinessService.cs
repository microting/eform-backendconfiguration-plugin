#nullable enable
namespace BackendConfiguration.Pn.Services.CompliancePropertyCard;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceLocations;
using ComplianceProperties;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceProperties;
using Infrastructure.Models.CompliancePropertyCard;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using WorkerTagMembership;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Klar til drift" (N5, spec 2026-12-26-compliance-n5-readiness-design.md): the one rule the property card's checklist
/// and the overview's tag both read, so they never disagree. Each item is true when the tab or page its button opens
/// would show something. Any number of properties costs a fixed number of queries. Read-only: Miljøteam is looked up,
/// never ensured.
/// </summary>
public sealed class PropertyReadinessService(
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IWorkerTagMembershipService membership)
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;

    public async Task<OperationDataResult<PropertyReadinessModel>> GetAsync(int propertyId,
        CancellationToken ct = default)
    {
        var result = await ForPropertiesAsync([propertyId], ct).ConfigureAwait(false);
        return result.TryGetValue(propertyId, out var model)
            ? new OperationDataResult<PropertyReadinessModel>(true, model)
            : throw ComplianceRequestException.NotFound(ComplianceLocationErrors.PropertyNotFound);
    }

    /// <summary>The overview's tag: "n af m" on each row, from the same rule as the card.</summary>
    public async Task FillAsync(IReadOnlyCollection<PropertyOverviewRow> rows, CancellationToken ct = default)
    {
        var readiness = await ForPropertiesAsync(rows.Select(x => x.Id).ToList(), ct).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (readiness.TryGetValue(row.Id, out var model))
            {
                row.ReadyCount = model.ReadyCount;
                row.ReadyTotal = model.ReadyTotal;
            }
        }
    }

    /// <summary>The live properties among <paramref name="propertyIds"/>, each with its items.</summary>
    public async Task<Dictionary<int, PropertyReadinessModel>> ForPropertiesAsync(IReadOnlyCollection<int> propertyIds,
        CancellationToken ct = default)
    {
        var ids = propertyIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var properties = await db.Properties.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Address, x.Street, x.ZipCode, x.City, x.CHR, x.CVR })
            .ToListAsync(ct).ConfigureAwait(false);
        if (properties.Count == 0)
        {
            return [];
        }

        ids = properties.Select(x => x.Id).ToList();
        var withAreas = (await CompliancePropertiesService.CountedAreas(db)
                .Where(x => ids.Contains(x.PropertyId)).Select(x => x.PropertyId).Distinct()
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var withControls = await WithControlsAsync(ids, ct).ConfigureAwait(false);

        await using var sdk = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        var withWorkers = await WithActiveWorkersAsync(sdk, ids, ct).ConfigureAwait(false);
        var miljoeteamTagId = await MiljoeteamTagIdAsync(sdk, ct).ConfigureAwait(false);
        var withMiljoeteam = miljoeteamTagId is { } tagId
            ? (await membership.GetLiveMemberSiteIdsByPropertyAndTagAsync(ids.Select(x => (x, tagId)).ToList(), ct)
                .ConfigureAwait(false))
            .Where(x => x.Value.Count > 0).Select(x => x.Key.PropertyId).ToHashSet()
            : [];

        return properties.ToDictionary(x => x.Id, x =>
        {
            var hasAddress = (Filled(x.Street) && Filled(x.ZipCode) && Filled(x.City)) || Filled(x.Address);
            List<PropertyReadinessItem> items =
            [
                Item(PropertyReadinessKeys.MasterData, hasAddress && Filled(x.CHR) && Filled(x.CVR)),
                Item(PropertyReadinessKeys.Areas, withAreas.Contains(x.Id)),
                Item(PropertyReadinessKeys.Workers, withWorkers.Contains(x.Id)),
                Item(PropertyReadinessKeys.Miljoeteam, withMiljoeteam.Contains(x.Id)),
                Item(PropertyReadinessKeys.Controls, withControls.Contains(x.Id))
            ];
            return new PropertyReadinessModel
            {
                Items = items, ReadyCount = items.Count(i => i.Ok), ReadyTotal = items.Count,
                MiljoeteamTagId = miljoeteamTagId
            };
        });
    }

    private static PropertyReadinessItem Item(string key, bool ok) => new() { Key = key, Ok = ok };

    private static bool Filled(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// The card's Kontroller tab is not empty: a live rollout covers the property, or a live rollout still holds live
    /// controls on it (not removed, not closed), as <see cref="PropertyCardService.GetControlsAsync"/> lists them.
    /// </summary>
    private async Task<HashSet<int>> WithControlsAsync(List<int> ids, CancellationToken ct)
    {
        var liveRollouts = db.ControlRollouts.Where(r => r.WorkflowState != Removed).Select(r => r.Id);
        var covered = await db.ControlRolloutProperties.AsNoTracking()
            .Where(x => ids.Contains(x.PropertyId) && x.WorkflowState != Removed
                        && liveRollouts.Contains(x.ControlRolloutId))
            .Select(x => x.PropertyId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        var holding = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => ids.Contains(x.PropertyId) && x.State != ControlState.Closed && x.WorkflowState != Removed
                        && liveRollouts.Contains(x.ControlRolloutId))
            .Select(x => x.PropertyId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return covered.Concat(holding).ToHashSet();
    }

    /// <summary>
    /// The card's Medarbejdere tab is not empty: a live PropertyWorker whose site is live and has a non-resigned
    /// worker, the rule of R9's list (the shared IndexDeviceUser).
    /// </summary>
    private async Task<HashSet<int>> WithActiveWorkersAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdk,
        List<int> ids, CancellationToken ct)
    {
        var links = await db.PropertyWorkers.AsNoTracking()
            .Where(x => ids.Contains(x.PropertyId) && x.WorkflowState != Removed)
            .Select(x => new { x.PropertyId, x.WorkerId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (links.Count == 0)
        {
            return [];
        }

        var siteIds = links.Select(x => x.WorkerId).Distinct().ToList();
        var active = (await sdk.Sites.AsNoTracking()
                .Where(s => siteIds.Contains(s.Id) && s.WorkflowState != Removed
                            && sdk.SiteWorkers.Any(sw => sw.SiteId == s.Id && !sw.Worker.Resigned))
                .Select(s => s.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        return links.Where(x => active.Contains(x.WorkerId)).Select(x => x.PropertyId).ToHashSet();
    }

    /// <summary>
    /// Miljøteam's tag while it is ok (R11: the lowest-id live setting of kind Miljøteam, on a live tag), else null.
    /// Missing or deleted outside: no property has a Miljøteam member. The same read as R10's
    /// ComplianceWorkerCoverageService.MiljoeteamTagIdAsync and R11's MiljoeteamStateAsync (both private).
    /// </summary>
    private async Task<int?> MiljoeteamTagIdAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdk,
        CancellationToken ct)
    {
        var tagId = await db.WorkerGroupSettings.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Kind == WorkerGroupKind.Miljoeteam)
            .OrderBy(x => x.Id).Select(x => (int?)x.TagId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return tagId != null && await sdk.Tags.AnyAsync(x => x.Id == tagId && x.WorkflowState == Created, ct)
            .ConfigureAwait(false)
            ? tagId
            : null;
    }
}
