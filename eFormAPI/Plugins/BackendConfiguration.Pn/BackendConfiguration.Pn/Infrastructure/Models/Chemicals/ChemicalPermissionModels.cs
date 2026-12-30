// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Chemicals;

/// <summary>The six chemical permission flags of spec §8.</summary>
public enum ChemicalPermission
{
    View,
    Register,
    Remove,
    Stock,
    ManageLocations,
    Admin
}

/// <summary>Flags of one worker on one property, as stored (Admin not expanded).</summary>
public sealed record ChemicalPermissionFlagsModel(
    bool View, bool Register, bool Remove, bool Stock, bool ManageLocations, bool Admin)
{
    public static readonly ChemicalPermissionFlagsModel None = new(false, false, false, false, false, false);

    public static readonly ChemicalPermissionFlagsModel All = new(true, true, true, true, true, true);

    /// <summary>Admin implies every flag (spec §8).</summary>
    public ChemicalPermissionFlagsModel Effective() => Admin ? All : this;

    public bool Allows(ChemicalPermission permission)
    {
        var effective = Effective();
        return permission switch
        {
            ChemicalPermission.View => effective.View,
            ChemicalPermission.Register => effective.Register,
            ChemicalPermission.Remove => effective.Remove,
            ChemicalPermission.Stock => effective.Stock,
            ChemicalPermission.ManageLocations => effective.ManageLocations,
            ChemicalPermission.Admin => effective.Admin,
            _ => false
        };
    }
}

/// <summary>One worker's stored flags on a property, for the permission screens (app 8, web W4).</summary>
public sealed record ChemicalWorkerPermissionModel(int WorkerId, string WorkerName, ChemicalPermissionFlagsModel Flags);
