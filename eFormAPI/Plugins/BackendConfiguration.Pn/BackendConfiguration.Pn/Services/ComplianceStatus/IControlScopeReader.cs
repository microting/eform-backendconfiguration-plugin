#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>
/// A set's controls: which keys a set has, their current Main link, names and states, the template's fields and the
/// folder tree. Shared by the Status tab and the control reports. The module switch is not read here; its callers read it.
/// </summary>
internal interface IControlScopeReader
{
    // What ComplianceStatusService needs.
    Task<IReadOnlyList<ControlKey>> KeysAsync(IReadOnlyCollection<int> setIds, IReadOnlyCollection<int>? propertyIds,
        CancellationToken ct);

    Task<ControlFacts> FactsAsync(IReadOnlyList<ControlTaskLink> mains, MicrotingDbContext sdk, CancellationToken ct);

    IQueryable<AdhocTaskEntity> OpenAdhocTasks();

    /// <summary>The ids among <paramref name="taskIds"/> that are open Adhoc tasks now.</summary>
    Task<HashSet<int>> OpenTaskIdsAsync(IReadOnlyCollection<int> taskIds, CancellationToken ct);

    /// <summary>
    /// Open follow-ups per control, now (not per period): the distinct open Adhoc tasks of the hits of the control's
    /// links. <paramref name="controlOfLink"/> maps each link id of a key to its control's (Main) link id; see
    /// <see cref="ControlScopeReader.ControlOfLink"/>. The one rule behind the Status tab and the report's key figures.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>> OpenFollowUpsAsync(IReadOnlyDictionary<int, int> controlOfLink,
        CancellationToken ct);

    Task<List<ControlSubControlModel>> SubControlsAsync(MicrotingDbContext sdk, int templateId, int languageId,
        CancellationToken ct);

    Task<Dictionary<int, string>> FieldLabelsAsync(MicrotingDbContext sdk, IReadOnlyCollection<int> fieldIds,
        int languageId, CancellationToken ct);

    /// <summary>The folder tree for the templates: each template's top-level folder, folder names, "at or below".</summary>
    Task<ControlFolderLookup> FoldersAsync(IReadOnlyCollection<int> templateIds, CancellationToken ct);

    // For the report.
    /// <summary>The live rollout properties of the set, by name. Never throws on an empty set.</summary>
    Task<IReadOnlyList<int>> LivePropertiesAsync(int setId, CancellationToken ct);

    Task<IReadOnlyList<ReportControl>> ReportControlsAsync(ControlReportScope scope, int propertyId,
        CancellationToken ct);
}
