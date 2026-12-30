// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;

public interface IBackendConfigurationLocalizationService
{
    string GetString(string key);
    string GetString(string format, params object[] args);

    string GetStringWithFormat(string format,
        params object[] args);
}