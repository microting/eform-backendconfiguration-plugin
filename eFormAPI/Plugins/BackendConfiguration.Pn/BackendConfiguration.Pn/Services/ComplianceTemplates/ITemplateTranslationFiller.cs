#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// Fills the translations of a compliance template's SDK form: name and description (the parent
/// CheckListTranslation), field labels and descriptions (FieldTranslation) and option texts
/// (FieldOptionTranslation). Danish is the source language. Every active SDK language ends with a row for
/// every text, so the SDK can read the form in any language.
/// </summary>
public interface ITemplateTranslationFiller
{
    /// <param name="changedDanishSubjects">
    /// (kind, subjectId) whose Danish text changed in this save; null means all of them (the publisher, the
    /// first save). A text with a live ControlTranslationEdit marker is never written.
    /// </param>
    Task<TemplateTranslationResult> FillAsync(MicrotingDbContext sdkDb, BackendConfigurationPnDbContext pnDb,
        int controlTemplateId, IReadOnlySet<(ControlTextKind Kind, int SubjectId)>? changedDanishSubjects,
        CancellationToken ct = default);
}

public sealed record TemplateTranslationResult(int Translated, int FellBackToDanish, bool StoppedAfterFailures)
{
    /// <summary>
    /// Texts that were due (new, or their Danish text changed) but got no translation although the host has a
    /// translator: a missing row got the Danish text, an existing row kept its old text. 0 when every due text was
    /// translated, and always 0 on a host without a translator.
    /// </summary>
    public int Untranslated { get; init; }
}
