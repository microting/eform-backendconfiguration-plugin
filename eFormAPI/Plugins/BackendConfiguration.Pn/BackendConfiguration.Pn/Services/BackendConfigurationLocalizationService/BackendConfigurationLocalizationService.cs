// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;

using Microsoft.Extensions.Localization;
using System.Linq;
using Microting.eFormApi.BasePn.Localization.Abstractions;

public class BackendConfigurationLocalizationService : IBackendConfigurationLocalizationService
{
    private readonly IStringLocalizer _localizer;

    // ReSharper disable once SuggestBaseTypeForParameter
    public BackendConfigurationLocalizationService(IEformLocalizerFactory factory)
    {
        _localizer = factory.Create(typeof(EformBackendConfigurationPlugin));
    }

    public string GetString(string key)
    {
        var str = _localizer[key];
        return str.Value;
    }

    public string GetString(string format, params object[] args)
    {
        var message = _localizer[format];
        if (message?.Value == null)
        {
            return null;
        }

        return string.Format(message.Value, args);
    }

    public string GetStringWithFormat(string format,
        params object[] args)
    {
        if (string.IsNullOrEmpty(format))
        {
            return format;
        }

        var message = _localizer[format];
        if (message?.Value == null)
        {
            return null;
        }

        if (args != null && args.Any())
        {
            return string.Format(message.Value, args);
        }

        return message.Value;
    }
}