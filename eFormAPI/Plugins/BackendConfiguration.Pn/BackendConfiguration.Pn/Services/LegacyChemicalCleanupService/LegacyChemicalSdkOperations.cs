// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.LegacyChemicalCleanupService;

using System;
using System.Threading.Tasks;
using Microting.eFormApi.BasePn.Abstractions;

public class LegacyChemicalSdkOperations(IEFormCoreService coreHelper) : ILegacyChemicalSdkOperations
{
    public async Task DeleteCaseAsync(int microtingUid)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await EnsureCaseDeletedAsync(core.CaseDelete(microtingUid), microtingUid, CaseDeleteTimeout)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Core.CaseDelete retries "parsing in progress" for up to about 7 hours;
    /// the cleanup gives up on one case after this long and records it as failed.
    /// </summary>
    internal static readonly TimeSpan CaseDeleteTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Awaits <paramref name="caseDelete"/> for at most <paramref name="timeout"/>
    /// (a <see cref="TimeoutException"/> after that; the SDK call itself is not
    /// cancellable and runs on) and throws when it reports false, so the caller
    /// records a failure instead of a deleted case.
    /// </summary>
    internal static async Task EnsureCaseDeletedAsync(Task<bool> caseDelete, int microtingUid, TimeSpan timeout)
    {
        if (!await caseDelete.WaitAsync(timeout).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Core.CaseDelete({microtingUid}) returned false.");
        }
    }

    public async Task DeleteEntityGroupAsync(string entityGroupMicrotingUid)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await core.EntityGroupDelete(entityGroupMicrotingUid).ConfigureAwait(false);
    }
}
