#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.GrpcServices;

/// <summary>
/// <c>GetEntityList</c> (capability <c>entity_lists</c>): the items of one
/// entity list, so the app can answer EntitySelect / EntitySearch fields offline.
/// </summary>
public partial class EventsGrpcService
{
    /// <summary>
    /// One entity list, looked up by the group's <c>MicrotingUid</c> (what
    /// <c>FormField.entity_group_id</c> carries; never the local
    /// <c>EntityGroups.Id</c>). Items are the group's entries that are neither
    /// <c>Removed</c> nor <c>FailedToSync</c>, ordered by <c>DisplayIndex</c>
    /// then <c>Name</c>; each <c>id</c> is the local <c>EntityItems.Id</c>,
    /// the value the app saves.
    /// <para>
    /// <c>version</c> is <c>"{itemCount}:{ticks}"</c>, the ticks being the
    /// latest <c>UpdatedAt</c> of the group and all its items, removed ones
    /// included, so a removal changes it. A matching <c>known_version</c> gets
    /// <c>not_modified</c> and no items. Any group in the tenant may be read.
    /// </para>
    /// </summary>
    public override async Task<GetEntityListResponse> GetEntityList(
        GetEntityListRequest request,
        ServerCallContext context)
    {
        await siteResolver.GetSdkSiteIdAsync().ConfigureAwait(false);

        var cancellationToken = context.CancellationToken;
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        var microtingUid = request.EntityGroupId.ToString(CultureInfo.InvariantCulture);
        var group = await sdkDbContext.EntityGroups
            .AsNoTracking()
            .Where(g => g.MicrotingUid == microtingUid
                        && g.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(g => g.Id)
            .Select(g => new { g.Id, g.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (group == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound,
                $"Entity list {request.EntityGroupId} not found"));
        }

        var activeItems = sdkDbContext.EntityItems
            .AsNoTracking()
            .Where(i => i.EntityGroupId == group.Id
                        && i.WorkflowState != Constants.WorkflowStates.Removed
                        && i.WorkflowState != Constants.WorkflowStates.FailedToSync);

        // The version is computed before any item is read, so an unchanged
        // list costs two aggregate queries, not a full read.
        var itemCount = await activeItems.CountAsync(cancellationToken).ConfigureAwait(false);
        var latestItemUpdate = await sdkDbContext.EntityItems
            .Where(i => i.EntityGroupId == group.Id)
            .MaxAsync(i => i.UpdatedAt, cancellationToken)
            .ConfigureAwait(false);
        var latestUpdate = new[] { group.UpdatedAt, latestItemUpdate }.Max() ?? DateTime.MinValue;
        var version = string.Create(CultureInfo.InvariantCulture, $"{itemCount}:{latestUpdate.Ticks}");

        if (request.KnownVersion == version)
        {
            return new GetEntityListResponse { Version = version, NotModified = true };
        }

        var items = await activeItems
            .OrderBy(i => i.DisplayIndex)
            .ThenBy(i => i.Name)
            .ThenBy(i => i.Id)
            .Select(i => new EntityListItem
            {
                Id = i.Id,
                Name = i.Name ?? "",
                Description = i.Description ?? "",
                DisplayIndex = i.DisplayIndex
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var response = new GetEntityListResponse { Version = version };
        response.Items.AddRange(items);
        return response;
    }
}
