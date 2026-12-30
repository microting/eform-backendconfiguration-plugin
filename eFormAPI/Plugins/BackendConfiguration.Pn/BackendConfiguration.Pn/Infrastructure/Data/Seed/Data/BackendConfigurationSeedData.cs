// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Data.Seed.Data;

using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

public class BackendConfigurationSeedData : IPluginConfigurationSeedData
{
    internal const string TagBackendConfigurationSettingsName = "BackendConfigurationSettings";
    public PluginConfigurationValue[] Data =>
    [
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:ReportSubHeaderName",
            Value = ""
        },
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:ReportHeaderName",
            Value = ""
        },
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:MaxChrNumbers",
            Value = "1000"
        },
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:MaxCvrNumbers",
            Value = "1000"
        },
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:MinAppVersionAndroid",
            Value = ""
        },
        new PluginConfigurationValue
        {
            Name = $"{TagBackendConfigurationSettingsName}:MinAppVersionIos",
            Value = ""
        }
        // NOT seeded here, deliberately:
        // BackendConfigurationSettings:EformFirebaseServiceAccountJson, the
        // Firebase service-account key read by
        // Services/PushNotificationService.
        //
        // It follows its sibling secret,
        // BackendConfigurationSettings:AdhocFirebaseServiceAccountJson (read by
        // AdhocReminderJob in eform-service-backendconfiguration-plugin, and
        // now also by the plugin's adhoc sender), which
        // is likewise absent here and written out of band by the fleet script.
        // A seeded empty row would buy nothing - the sender reads the key with
        // FirstOrDefault(...)?.Value and treats absent and empty identically -
        // while adding a real hazard: BackendConfigurationPluginSeed.SeedData
        // is a non-atomic Any()/Add()/SaveChanges() against an unconstrained
        // Name column, so several hosts booting at once on the first deploy
        // after this change can each insert the row. BasePn's
        // PluginConfigurationProvider.Load then ToDictionary()s by Name and
        // throws on the duplicate, and the plugin fails to load on every host
        // from then on. The keys above predate that risk; a new one need not
        // take it.
    ];
}