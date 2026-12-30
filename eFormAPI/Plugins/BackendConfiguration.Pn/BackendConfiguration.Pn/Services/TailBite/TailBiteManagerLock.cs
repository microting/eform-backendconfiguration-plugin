// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Threading.Tasks;

/// <summary>
/// The manager-then-lock shape every TailBite manager write shares: check the caller on the property, take the
/// property lock, and check again on committed state before the work runs.
/// </summary>
internal static class TailBiteManagerLock
{
    public static Task RunAsync(ITailBitePropertyLock propertyLock, ITailBiteAccess access, int callerSiteId, int propertyId, Func<Task> work)
        => RunAsync(propertyLock, access, callerSiteId, propertyId, async () => { await work(); return true; });

    public static async Task<T> RunAsync<T>(ITailBitePropertyLock propertyLock, ITailBiteAccess access, int callerSiteId, int propertyId,
        Func<Task<T>> work)
    {
        await access.RequireManagerAsync(callerSiteId, propertyId);
        return await propertyLock.RunLockedAsync(propertyId, async () =>
        {
            // The pre-lock check may be stale by the time the lock is granted; repeat it on committed state.
            await access.RequireManagerAsync(callerSiteId, propertyId);
            return await work();
        });
    }
}
