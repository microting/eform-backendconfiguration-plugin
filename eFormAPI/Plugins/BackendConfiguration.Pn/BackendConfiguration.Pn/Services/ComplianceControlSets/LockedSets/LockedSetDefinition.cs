#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;

/// <summary>One locked control set Microting ships (one embedded file under Resources/ComplianceSets).</summary>
public sealed record LockedSetDefinition(
    string Key, int Version, string NameDa, string? DescriptionDa, IReadOnlyList<LockedSetEntry> Templates);

/// <summary>
/// A template of a locked set, named by the locked template's key, and where it applies. <c>AddedInVersion</c> is the
/// set version that first shipped the row; left out, it is the file's version. A customer who first gets the set at a
/// later version thus gets the same marks as one who upgraded.
/// </summary>
public sealed record LockedSetEntry(
    string TemplateKey, ControlAppliesTo AppliesTo, int SortOrder, int? FallbackRepeatType, int? FallbackRepeatEvery,
    int? AddedInVersion = null);
