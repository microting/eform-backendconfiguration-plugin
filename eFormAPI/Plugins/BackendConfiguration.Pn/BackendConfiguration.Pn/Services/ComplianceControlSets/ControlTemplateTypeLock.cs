#nullable enable
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>
/// Whether a template's type is locked (Q-S2): once the template is in use its type never changes, in either
/// direction, and only "Kopiér som …" makes one of another type.
/// </summary>
internal static class ControlTemplateTypeLock
{
    /// <summary>
    /// In use: part of a live set, behind a control that is not closed, placed on a property, or with any logbook
    /// entry (removed or not). From EB3 also an eBoard placement.
    /// </summary>
    internal static async Task<bool> IsLockedAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        await ControlTemplateUsage.IsInSetAsync(db, controlTemplateId, ct).ConfigureAwait(false) ||
        await ControlTemplateUsage.HasLiveLinkAsync(db, controlTemplateId, ct).ConfigureAwait(false) ||
        await ControlTemplateUsage.IsPlacedAsync(db, controlTemplateId, ct).ConfigureAwait(false) ||
        await ControlTemplateUsage.HasEntriesAsync(db, controlTemplateId, ct).ConfigureAwait(false);
}
