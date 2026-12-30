// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using Infrastructure.Models.Chemicals;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>Stock amount rules. Amounts are decimal(18,3); the wire carries thousandths.</summary>
public static class ChemicalQuantity
{
    /// <summary>One million L/kg: anything larger is a unit mistake, not stock.</summary>
    public const decimal MaxAmount = 1_000_000m;

    /// <summary>The positive amount a Received/Consumed/initial entry moves.</summary>
    public static decimal ResolveMovedAmount(ChemicalStockAmountModel amount)
    {
        if (amount == null)
        {
            throw new ArgumentException("An amount is required.");
        }

        RequireUnit(amount.Unit);
        if (amount.ContainerSize is { } size)
        {
            RequireQuantity(size, "container size", allowZero: false);
        }

        if (amount.ContainerCount is <= 0)
        {
            throw new ArgumentException("The container count must be greater than zero.");
        }

        decimal value;
        if (amount.Amount is { } explicitAmount)
        {
            value = explicitAmount;
        }
        else if (amount.ContainerSize is { } containerSize && amount.ContainerCount is { } count)
        {
            value = containerSize * count;
        }
        else
        {
            throw new ArgumentException("Give an amount, or a container size and a container count.");
        }

        RequireQuantity(value, "amount", allowZero: false);
        return value;
    }

    /// <summary>The counted balance an Adjusted entry sets (zero allowed: the container is empty).</summary>
    public static decimal ResolveCountedBalance(ChemicalStockAmountModel amount)
    {
        if (amount?.Amount is not { } counted)
        {
            throw new ArgumentException("An adjustment needs the counted amount.");
        }

        RequireUnit(amount.Unit);
        RequireQuantity(counted, "counted amount", allowZero: true);
        return counted;
    }

    public static decimal RequireMoveAmount(decimal amount)
    {
        RequireQuantity(amount, "amount to move", allowZero: false);
        return amount;
    }

    public static void RequireUnit(ChemicalStockUnitEnum unit)
    {
        if (!System.Enum.IsDefined(unit))
        {
            throw new ArgumentException("A unit (L or kg) is required.");
        }
    }

    public static long ToMilli(decimal value) =>
        (long)decimal.Round(value * 1000m, 0, MidpointRounding.AwayFromZero);

    public static decimal FromMilli(long milli) => milli / 1000m;

    private static void RequireQuantity(decimal value, string what, bool allowZero)
    {
        if (!allowZero && value <= 0)
        {
            throw new ArgumentException($"The {what} must be greater than zero.");
        }

        if (value < 0)
        {
            throw new ArgumentException($"The {what} cannot be negative.");
        }

        if (value > MaxAmount)
        {
            throw new ArgumentException($"The {what} is larger than {MaxAmount}.");
        }

        if (decimal.Round(value, 3) != value)
        {
            throw new ArgumentException($"The {what} has more than three decimals.");
        }
    }
}
