// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;

public static class UserNameComparerHelper
{
    /// <summary>
    /// Case-insensitive name comparer for the CURRENT user's UI language, so
    /// alphabetical lists collate per that language's rules — Danish ('da')
    /// puts æ/ø/å after z (a…zæøå) while English keeps plain a–z order.
    /// Falls back to ordinal for unauthenticated callers (gRPC/background)
    /// or when the user's language cannot be resolved.
    /// </summary>
    public static async Task<StringComparer> GetForCurrentUser(IUserService userService, ILogger logger)
    {
        try
        {
            if (userService.UserId < 1)
            {
                // No authenticated user (gRPC/background callers) — skip the
                // lookup entirely; GetCurrentUserLanguage would throw.
                return StringComparer.OrdinalIgnoreCase;
            }

            var languageCode = (await userService.GetCurrentUserLanguage())?.LanguageCode;
            if (!string.IsNullOrWhiteSpace(languageCode))
            {
                return StringComparer.Create(CultureInfo.GetCultureInfo(languageCode), true);
            }
        }
        catch (Exception e)
        {
            logger.LogDebug(e,
                "Could not resolve the current user's language for name sorting; falling back to ordinal");
        }

        return StringComparer.OrdinalIgnoreCase;
    }
}
