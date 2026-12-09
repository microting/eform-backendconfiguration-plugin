#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Write plumbing shared by every Adhoc write path.</summary>
public static class AdhocWrite
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction through the execution strategy (the context has
    /// EnableRetryOnFailure, which refuses a user transaction otherwise). Inside an already open transaction the work
    /// joins it instead of nesting. <paramref name="work"/> may run more than once on a transient failure, so it must
    /// load what it changes itself.
    /// </summary>
    public static async Task<T> InTransactionAsync<T>(BackendConfigurationPnDbContext db, Func<Task<T>> work)
    {
        if (db.Database.CurrentTransaction != null)
        {
            return await work();
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var result = await work();
            await tx.CommitAsync();
            return result;
        });
    }

    /// <summary><see cref="InTransactionAsync{T}"/> for work without a result.</summary>
    public static Task InTransactionAsync(BackendConfigurationPnDbContext db, Func<Task> work) =>
        InTransactionAsync(db, async () =>
        {
            await work();
            return true;
        });

    /// <summary>Bumps the task's UpdatedAt (delta sync, §10.1). No Versions row, no EditVersion change.</summary>
    public static Task TouchAsync(BackendConfigurationPnDbContext db, int taskId)
    {
        var now = DateTime.UtcNow;
        return db.AdhocTasks
            .Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, now));
    }
}
