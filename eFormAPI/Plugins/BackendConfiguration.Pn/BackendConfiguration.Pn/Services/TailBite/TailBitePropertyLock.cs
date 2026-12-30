// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Data;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <remarks>
/// Entities loaded before RunLockedAsync are detached when it starts (the change tracker is cleared).
/// Inside <c>work</c>, re-query every entity you check or mutate; do not Reload or mutate a pre-lock
/// instance, because PnBase.Update on a detached entity saves nothing.
/// A failure before the commit may be retried by the execution strategy, which runs <c>work</c> again on a clean
/// tracker. Once the commit has started its outcome is unknown, so <c>work</c> is never re-run: any failure from
/// then on surfaces as a <see cref="TailBiteConflictException"/> telling the caller to refresh before retrying.
/// </remarks>
public interface ITailBitePropertyLock
{
    Task<T> RunLockedAsync<T>(int propertyId, Func<Task<T>> work);  // throws TailBiteNotFoundException if no TailBiteProperty row
    Task RunLockedAsync(int propertyId, Func<Task> work);
}

public class TailBitePropertyLock(BackendConfigurationPnDbContext db) : ITailBitePropertyLock
{
    public Task RunLockedAsync(int propertyId, Func<Task> work)
        => RunLockedAsync(propertyId, async () => { await work(); return true; });

    public Task<T> RunLockedAsync<T>(int propertyId, Func<Task<T>> work)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            // Detach anything a failed earlier attempt left pending, so a retry cannot insert it twice.
            db.ChangeTracker.Clear();
            // READ COMMITTED: every statement after the lock sees all rows committed before the lock was granted.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var committing = false;
            try
            {
                // First statement of the transaction (§6.2). A plain statement rather than SqlQuery/FromSql, as in
                // EventDeployService's Compliances claim: EF composes those into a derived table, and the lock must
                // not depend on how the server treats FOR UPDATE inside one.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT `Id` FROM `TailBiteProperties` WHERE `PropertyId` = {propertyId} FOR UPDATE");
                if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId))
                    throw new TailBiteNotFoundException($"Tail bite is not set up for property {propertyId}.");
                var result = await work();
                committing = true;
                await tx.CommitAsync();
                return result;
            }
            catch (Exception e) when (committing)
            {
                // The commit may have landed, so re-running `work` could apply it twice. Even a transient failure is
                // wrapped in an exception the execution strategy does not retry.
                db.ChangeTracker.Clear();
                throw new TailBiteConflictException("The change may have been saved; refresh and check before retrying.", e);
            }
            catch
            {
                db.ChangeTracker.Clear();
                try { await tx.RollbackAsync(); }
                catch { /* the original exception is the one that matters; a dead connection rolls back on its own */ }
                throw;
            }
        });
    }
}
