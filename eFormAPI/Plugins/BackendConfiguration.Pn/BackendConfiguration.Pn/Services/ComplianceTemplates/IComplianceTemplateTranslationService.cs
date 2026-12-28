#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// "Oversæt N skabeloner" on Tjeklister: every listed template with a text that has no row in an active language is
/// filled by <see cref="ITemplateTranslationFiller"/>. Only missing rows are written, so existing translations, hand
/// edits and Microting's own English (Niels's word list) are kept.
/// </summary>
public interface IComplianceTemplateTranslationService
{
    Task<OperationDataResult<ComplianceTemplateTranslationStatusModel>> GetStatusAsync(CancellationToken ct = default);

    /// <summary>
    /// Fills the next batch of templates (the page repeats while <c>Remaining</c> drops); refused (409) on a host
    /// without a translation service.
    /// </summary>
    Task<OperationDataResult<ComplianceTemplateTranslationResultModel>> TranslateAllAsync(
        CancellationToken ct = default);
}
