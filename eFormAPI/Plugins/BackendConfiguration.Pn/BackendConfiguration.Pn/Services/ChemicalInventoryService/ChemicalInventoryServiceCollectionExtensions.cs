// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SharedAreas;

public static class ChemicalInventoryServiceCollectionExtensions
{
    /// <summary>
    /// Everything ChemicalsGrpcService and ChemicalsController need. The host
    /// provides BaseDbContext, IEFormCoreService and the DbContexts; the plugin
    /// registers IAdhocPhotoStorage itself.
    /// </summary>
    public static IServiceCollection AddChemicalInventory(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<IChemicalPermissionService, ChemicalPermissionService>();
        services.AddTransient<IChemicalRegisterReader, ChemicalRegisterReader>();
        services.AddTransient<IChemicalNameDirectory, ChemicalNameDirectory>();
        services.AddTransient<IChemicalInventoryService, ChemicalInventoryService>();
        // Kemi's places are shared areas (R15): its place writes share "Områder"'s lock and transaction.
        services.TryAddTransient<SharedAreaWriter>();
        services.TryAddTransient<IChemicalAreaGuard, ChemicalAreaGuard>();
        services.AddHttpClient<IChemicalBaseClient, ChemicalBaseClient>((provider, http) =>
        {
            // ChemicalBaseClient bounds each SDS download itself (SdsDownloadTimeout)
            // and builds its URLs from the options; this is only a backstop.
            var options = provider.GetRequiredService<IOptions<ChemicalBaseOptions>>().Value;
            http.Timeout = options.SdsDownloadTimeout + TimeSpan.FromSeconds(30);
        });
        return services;
    }

    /// <summary>Binds ChemicalBase:BaseUrl (env ChemicalBase__BaseUrl).</summary>
    public static IServiceCollection AddChemicalBaseOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ChemicalBaseOptions>().Bind(configuration.GetSection(ChemicalBaseOptions.SectionName));
        return services;
    }
}
