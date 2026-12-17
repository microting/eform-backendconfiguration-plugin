#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;

/// <summary>
/// Natural ("human") name order for adhoc pickers. Not implemented yet: placeholder so the tests compile.
/// </summary>
public sealed class AdhocNaturalOrder : IComparer<string?>
{
    public static readonly AdhocNaturalOrder Instance = new();

    private AdhocNaturalOrder()
    {
    }

    public int Compare(string? x, string? y) => string.CompareOrdinal(x, y);
}
