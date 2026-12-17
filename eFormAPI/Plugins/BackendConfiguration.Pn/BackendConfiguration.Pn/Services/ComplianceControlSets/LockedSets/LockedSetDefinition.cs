#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>One locked control set Microting ships (one embedded file under Resources/ComplianceSets).</summary>
public sealed record LockedSetDefinition(
    string Key, int Version, string NameDa, string? DescriptionDa, IReadOnlyList<LockedSetEntry> Templates);

/// <summary>A template of a locked set, named by the locked template's key, and where it applies.</summary>
public sealed record LockedSetEntry(
    string TemplateKey, ControlAppliesTo AppliesTo, int SortOrder, int? FallbackRepeatType, int? FallbackRepeatEvery);
