#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// One translator run: a text is asked for once per target language, successful or not, and no more are
/// attempted after a call throws or after <see cref="MaxConsecutiveFailures"/> unsuccessful answers in a row
/// (the same rules as TaskTranslationFiller). A null translator stands for a host without a translation service.
/// </summary>
internal sealed class TemplateTextTranslator(
    Func<string, string, Task<OperationDataResult<string>>>? translate, ILogger logger)
{
    internal const int MaxConsecutiveFailures = 2;

    private readonly Dictionary<(string Text, string Target), string?> _answers = new();
    private int _consecutiveFailures;

    public bool Stopped { get; private set; }

    /// <summary>False on a host without a translation service.</summary>
    public bool Available => translate != null;

    /// <summary>The translation, or null when there is none (no translator, stopped, or this answer failed).</summary>
    public async Task<string?> TranslateAsync(string text, string targetCode)
    {
        if (translate == null)
        {
            return null;
        }

        if (_answers.TryGetValue((text, targetCode), out var cached))
        {
            return cached;
        }

        if (Stopped)
        {
            return null;
        }

        string? translated = null;
        try
        {
            var result = await translate(text, targetCode).ConfigureAwait(false);
            if (result is { Success: true } && !string.IsNullOrWhiteSpace(result.Model))
            {
                translated = result.Model;
                _consecutiveFailures = 0;
            }
            else
            {
                logger.LogWarning("TemplateTranslationFiller: translation to {Code} failed: {Message}",
                    targetCode, result?.Message);
                Stopped = ++_consecutiveFailures >= MaxConsecutiveFailures;
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "TemplateTranslationFiller: translation to {Code} threw; no more are attempted",
                targetCode);
            Stopped = true;
        }

        _answers[(text, targetCode)] = translated;
        return translated;
    }
}
