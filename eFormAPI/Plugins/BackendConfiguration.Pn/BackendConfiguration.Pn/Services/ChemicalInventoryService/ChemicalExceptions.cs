// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;

// Typed outcomes of ChemicalInventoryService. The gRPC adapter maps them to
// NOT_FOUND / PERMISSION_DENIED / FAILED_PRECONDITION / ALREADY_EXISTS /
// UNAVAILABLE; ArgumentException means INVALID_ARGUMENT.

public class ChemicalNotFoundException(string message) : Exception(message);

public class ChemicalPermissionDeniedException(string message) : Exception(message);

public class ChemicalPreconditionException(string message) : Exception(message);

public class ChemicalConflictException(string message) : Exception(message);

/// <summary>
/// The name is kept by a closed area (R3: a closed area keeps its name; it can be reopened in "Områder"). gRPC answers
/// ALREADY_EXISTS with the stable detail <see cref="Detail"/>; a plain duplicate name keeps its message.
/// </summary>
public class ChemicalAreaClosedException(string message) : ChemicalConflictException(message)
{
    public const string Detail = "area_closed";
}

public class ChemicalUnavailableException(string message, Exception innerException = null)
    : Exception(message, innerException);
