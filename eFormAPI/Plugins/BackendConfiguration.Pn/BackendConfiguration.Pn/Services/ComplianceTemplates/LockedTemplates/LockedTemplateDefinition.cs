#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;

/// <summary>
/// One of Microting's locked templates as it is shipped (an embedded file in Resources/ComplianceTemplates).
/// <paramref name="Key"/> matches ControlTemplates.SourceKey; a higher <paramref name="Version"/> updates the
/// published template in place. <paramref name="FolderPath"/> runs from the root folder down.
/// </summary>
public sealed record LockedTemplateDefinition(
    string Key,
    int Version,
    IReadOnlyList<LockedFolderRef> FolderPath,
    ControlTemplateType Type,
    LockedTexts Da,
    LockedTexts? En,
    IReadOnlyList<LockedFieldDefinition> Fields);

/// <summary>
/// A locked folder, matched by <paramref name="Key"/> (ControlFolders.SourceKey). <paramref name="SortOrder"/> is
/// written when the folder is created (0 when not given); an existing folder keeps its own.
/// </summary>
public sealed record LockedFolderRef(string Key, string Name, int? SortOrder = null);

/// <summary>The template's name and description in one language.</summary>
public sealed record LockedTexts(string Name, string? Description);

/// <summary>
/// One field, matched by <paramref name="Key"/> (ControlTemplateFields.FieldKey). The type of a key never changes
/// (a different question gets a new key). Unit, limits and decimals are for Number only.
/// </summary>
public sealed record LockedFieldDefinition(
    string Key,
    string FieldType,
    bool Required,
    LockedFieldTexts Da,
    LockedFieldTexts? En,
    IReadOnlyList<LockedOption> Options,
    string? UnitName,
    string? MinValue,
    string? MaxValue,
    int? DecimalCount,
    FieldFrequencyUnit? FrequencyUnit,
    int? FrequencyEvery,
    IReadOnlyList<ComplianceFieldRuleModel> Rules);

/// <summary>A field's label and description in one language.</summary>
public sealed record LockedFieldTexts(string Label, string? Description);

/// <summary>An option of a select field, matched by <paramref name="Key"/> within its field.</summary>
public sealed record LockedOption(string Key, string Da, string? En);
