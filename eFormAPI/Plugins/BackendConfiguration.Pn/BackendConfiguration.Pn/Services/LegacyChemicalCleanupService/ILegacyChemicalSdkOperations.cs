// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.LegacyChemicalCleanupService;

using System.Threading.Tasks;

/// <summary>
/// The SDK calls the cleanup makes that talk to the Microting cloud. Core is
/// concrete with non-virtual members, so this seam is what lets the cleanup be
/// tested without cloud credentials. It covers the cleanup's deletes of cases
/// (deployed into the legacy folders, and the planned cases that
/// BackendConfigurationPropertyAreasServiceHelper.DeleteAreaPropertyAsync is
/// handed this seam for) and of the legacy entity lists. The rest of
/// DeleteAreaPropertyAsync (folders, entity group) still goes through the real Core.
/// </summary>
public interface ILegacyChemicalSdkOperations
{
    /// <summary>Throws when the case was not deleted or the cloud did not answer in time.</summary>
    Task DeleteCaseAsync(int microtingUid);

    Task DeleteEntityGroupAsync(string entityGroupMicrotingUid);
}
