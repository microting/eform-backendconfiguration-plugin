// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

public interface ITailBiteAccess
{
    Task<int> RequireCallerSiteAsync();                       // 0 → Forbidden; ambiguous email → Forbidden
    Task<PropertyWorker> RequireWorkerAsync(int siteId, int propertyId);
    Task<PropertyWorker> RequireManagerAsync(int siteId, int propertyId);
    Task<bool> IsManagerAsync(int siteId, int propertyId);
    /// <summary>Outbreak paths only (#1477): a switched-off property is refused like a foreign id; setup paths stay open.</summary>
    Task RequireEnabledAsync(int propertyId);
    /// <summary><see cref="RequireEnabledAsync"/>, then <see cref="RequireManagerAsync"/>.</summary>
    Task<PropertyWorker> RequireEnabledManagerAsync(int siteId, int propertyId);
}

public class TailBiteAccess(BackendConfigurationPnDbContext db, IGrpcSiteResolver resolver, ITailBiteWorkerEmailCounter emailCounter) : ITailBiteAccess
{
    public async Task<int> RequireCallerSiteAsync()
    {
        var site = await resolver.GetSdkSiteIdAsync();
        if (site == 0) throw new TailBiteForbiddenException("Caller has no resolvable worker identity.");
        if (await emailCounter.CountWorkersWithCallerEmailAsync() > 1)
            throw new TailBiteForbiddenException("Caller's email maps to several workers; ask an administrator to fix the worker list.");
        return site;
    }

    private IQueryable<PropertyWorker> ActiveWorkers(int siteId, int propertyId)
        => db.PropertyWorkers.Where(pw => pw.PropertyId == propertyId && pw.WorkerId == siteId
               && pw.WorkflowState != Constants.WorkflowStates.Removed);

    public async Task<PropertyWorker> RequireWorkerAsync(int siteId, int propertyId)
        => await ActiveWorkers(siteId, propertyId).FirstOrDefaultAsync()
           ?? throw new TailBiteForbiddenException("Caller is not a worker on this property.");

    // A worker can hold several rows on a property; any active row with the flag qualifies. The refusal carries the same
    // message as a missing id in the manager methods, so they cannot be used to probe which ids exist.
    public async Task<PropertyWorker> RequireManagerAsync(int siteId, int propertyId)
        => await ActiveWorkers(siteId, propertyId).FirstOrDefaultAsync(pw => pw.TailBiteManager)
           ?? throw TailBiteForbiddenException.NoAccess();

    public async Task<bool> IsManagerAsync(int siteId, int propertyId)
        => await ActiveWorkers(siteId, propertyId).AnyAsync(pw => pw.TailBiteManager);

    public async Task RequireEnabledAsync(int propertyId)
    {
        if (!await db.TailBiteProperties.AnyAsync(t => t.PropertyId == propertyId && t.Enabled))
            throw TailBiteForbiddenException.NoAccess();
    }

    public async Task<PropertyWorker> RequireEnabledManagerAsync(int siteId, int propertyId)
    {
        await RequireEnabledAsync(propertyId);
        return await RequireManagerAsync(siteId, propertyId);
    }
}
