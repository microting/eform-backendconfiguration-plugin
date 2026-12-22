#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>What a control report is read for: a set, the chosen properties, a folder and the templates left out.</summary>
internal sealed record ControlReportScope(int SetId, IReadOnlyCollection<int>? PropertyIds, int? ControlFolderId,
    IReadOnlySet<int> ExcludedTemplateIds);

/// <summary>One control of a property as a report shows it: the current Main link of its key. <paramref name="LinkIds"/> are all links of the key (every generation, own points).</summary>
internal sealed record ReportControl(int LinkId, int PropertyId, int TemplateId, int CheckListId, int FolderId,
    string GroupName, int LocationKey, string? AreaName, string Name, ControlEffectiveState State,
    IReadOnlyCollection<int> PlanningIds, IReadOnlyCollection<int> LinkIds);
