#nullable enable
using System;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;

namespace BackendConfiguration.Pn.Services.SdkCases;

/// <summary>
/// The SDK case's own part of a completion, as <c>EventsGrpcService.CompleteEvent</c> writes it (extracted, L3, so a
/// logbook entry is marked done the same way). The caller saves the case.
/// </summary>
internal static class SdkCaseCompletion
{
    /// <summary>Done at <paramref name="doneAt"/> by the site: Status 100.</summary>
    internal static void MarkDone(SdkCase sdkCase, DateTime doneAt, int sdkSiteId)
    {
        sdkCase.DoneAtUserModifiable = doneAt;
        sdkCase.DoneAt = doneAt;
        sdkCase.SiteId = sdkSiteId;
        sdkCase.Status = 100;
    }
}
