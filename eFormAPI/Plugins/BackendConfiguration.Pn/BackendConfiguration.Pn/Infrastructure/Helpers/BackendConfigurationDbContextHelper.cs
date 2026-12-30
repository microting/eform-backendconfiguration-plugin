// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;

namespace BackendConfiguration.Pn.Infrastructure.Helpers;

public class BackendConfigurationDbContextHelper
{
    private string ConnectionString { get;}

    public BackendConfigurationDbContextHelper(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public BackendConfigurationPnDbContext GetDbContext()
    {
        BackendConfigurationPnContextFactory contextFactory = new BackendConfigurationPnContextFactory();

        return contextFactory.CreateDbContext([ConnectionString]);
    }
}