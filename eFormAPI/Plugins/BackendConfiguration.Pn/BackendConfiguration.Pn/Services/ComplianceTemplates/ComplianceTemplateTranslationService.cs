#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Abstractions.Translation;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
/// <remarks>
/// The gaps are read by <see cref="TemplateTranslationGaps"/>; up to <see cref="BatchSize"/> of them are filled per
/// call, with no changed Danish text, so the filler only writes the missing rows. A call stops at the first template
/// whose filler stopped after repeated translator failures, as the filler itself does.
/// </remarks>
public sealed class ComplianceTemplateTranslationService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    ITemplateTranslationFiller translationFiller,
    IServiceProvider serviceProvider,
    ILogger<ComplianceTemplateTranslationService> logger) : IComplianceTemplateTranslationService
{
    /// <summary>Templates per request, so one request stays well inside a proxy's timeout; the page repeats it.</summary>
    internal const int BatchSize = 10;

    /// <summary>Only missing rows are filled; an existing row (a translation or a hand edit) is never rewritten.</summary>
    private static readonly IReadOnlySet<(ControlTextKind Kind, int SubjectId)> NoChangedDanish =
        new HashSet<(ControlTextKind, int)>();

    public async Task<OperationDataResult<ComplianceTemplateTranslationStatusModel>> GetStatusAsync(
        CancellationToken ct = default)
    {
        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var gaps = await TemplateTranslationGaps.FindAsync(sdk, dbContext, ct).ConfigureAwait(false);
        return new OperationDataResult<ComplianceTemplateTranslationStatusModel>(true,
            new ComplianceTemplateTranslationStatusModel { TemplateCount = gaps.Count, Available = HasTranslator() });
    }

    public async Task<OperationDataResult<ComplianceTemplateTranslationResultModel>> TranslateAllAsync(
        CancellationToken ct = default)
    {
        if (!HasTranslator())
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.TranslationUnavailable);
        }

        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var result = new ComplianceTemplateTranslationResultModel();
        var gaps = await TemplateTranslationGaps.FindAsync(sdk, dbContext, ct).ConfigureAwait(false);
        foreach (var templateId in gaps.Take(BatchSize))
        {
            // Not cancelled with the request: a template is always filled whole, also when the page left meanwhile.
            var filled = await translationFiller.FillAsync(sdk, dbContext, templateId, NoChangedDanish,
                CancellationToken.None).ConfigureAwait(false);
            result.Templates++;
            result.Translated += filled.Translated;
            result.Untranslated += filled.Untranslated;
            if (filled.StoppedAfterFailures)
            {
                result.Stopped = true;
                break;
            }
        }

        result.Remaining = (await TemplateTranslationGaps.FindAsync(sdk, dbContext, CancellationToken.None)
            .ConfigureAwait(false)).Count;
        return new OperationDataResult<ComplianceTemplateTranslationResultModel>(true, result);
    }

    private async Task<MicrotingDbContext> SdkAsync() =>
        (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();

    /// <summary>
    /// Whether the host has a configured translator, the one <see cref="TemplateTranslationFiller"/> resolves; false
    /// on an eFormApi.BasePn too old to know the type (touched only inside <see cref="IsConfigured"/>).
    /// </summary>
    private bool HasTranslator()
    {
        try
        {
            return IsConfigured(serviceProvider);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException
                                      or MissingMethodException)
        {
            logger.LogWarning(e, "ComplianceTemplateTranslationService: the host provides no translation service");
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsConfigured(IServiceProvider serviceProvider) =>
        serviceProvider.GetService<ITranslationService>() is { IsConfigured: true };
}
