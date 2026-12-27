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
    /// <summary>In use: part of a live set, or behind a control that is not closed.</summary>
    internal static async Task<bool> IsLockedAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        await ControlTemplateUsage.IsInSetAsync(db, controlTemplateId, ct).ConfigureAwait(false) ||
        await ControlTemplateUsage.HasLiveLinkAsync(db, controlTemplateId, ct).ConfigureAwait(false);

    // TODO(L3): the lock is complete only with the L2 tables (base release C). Add here
    // ControlTemplateUsage.IsPlacedAsync (a live LogbookPlacement) and HasEntriesAsync (any LogbookEntry, removed or
    // not); from EB3 also an eBoard placement. See docs/superpowers/specs/2026-12-27-compliance-logbook-l0-design.md.
}
