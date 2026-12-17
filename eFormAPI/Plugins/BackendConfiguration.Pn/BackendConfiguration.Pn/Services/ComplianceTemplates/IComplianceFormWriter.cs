#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// Writes a compliance template's SDK form through the SDK entities' Create/Update, so the SDK's version tables
/// (CheckListVersions, FieldVersions, ...) are written as by the host's editor. Used by the template service and by
/// the locked-template publisher. Nothing here removes a field or an option.
/// </summary>
public interface IComplianceFormWriter
{
    /// <summary>
    /// Creates the form: a parent CheckList with one child page, both hidden (out of "Mine eForms"); locked forms
    /// are also locked and not editable. Each text is written to the parent and to the page. The parent is tagged
    /// "Compliance (ny)" (<see cref="ComplianceTemplateTag"/>; the tag is created or revived when needed). Returns
    /// the parent id.
    /// </summary>
    Task<int> CreateFormAsync(MicrotingDbContext sdkDb, ComplianceFormSpec spec, bool locked, CancellationToken ct);

    /// <summary>
    /// Creates the fields without a FieldId on the form's page and updates the others (type, required, position,
    /// unit and limits, frequency, the given texts, options matched by key). Returns FieldKey -> FieldId.
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> UpsertFieldsAsync(MicrotingDbContext sdkDb, int checkListId,
        IReadOnlyList<ComplianceFieldSpec> fields, CancellationToken ct);

    /// <summary>Makes the field's live rules equal <paramref name="rules"/>, in order; unchanged rules are not written.</summary>
    Task ReplaceRulesAsync(BackendConfigurationPnDbContext pnDb, int fieldId, IReadOnlyList<ComplianceFieldRuleModel> rules,
        CancellationToken ct);
}

/// <summary>The form's texts per language (the template's name and description).</summary>
public sealed record ComplianceFormSpec(IReadOnlyList<ComplianceTextModel> Texts);

/// <summary>
/// One field to write. <paramref name="FieldId"/> null creates it. Texts and options are written for the languages
/// given; other languages are left as they are. Unit, limits and decimals are written for Number only.
/// </summary>
public sealed record ComplianceFieldSpec(
    int? FieldId,
    string FieldKey,
    string FieldType,
    bool Required,
    int DisplayIndex,
    IReadOnlyList<ComplianceFieldTextModel> Texts,
    IReadOnlyList<ComplianceOptionSpec> Options,
    string? UnitName,
    string? MinValue,
    string? MaxValue,
    int? DecimalCount,
    FieldFrequencyUnit? FrequencyUnit,
    int? FrequencyEvery);

/// <summary>One option of a select field, matched by <paramref name="Key"/> within its field.</summary>
public sealed record ComplianceOptionSpec(string Key, int DisplayOrder, IReadOnlyList<ComplianceOptionTextModel> Texts);
