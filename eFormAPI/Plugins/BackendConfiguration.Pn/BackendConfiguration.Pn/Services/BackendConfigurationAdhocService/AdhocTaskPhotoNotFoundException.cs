// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Thrown when a caller asks for an <c>AdhocTaskPhoto</c> (or its underlying
/// SDK <c>UploadedData</c> row / on-disk bytes) that does not exist, is
/// soft-deleted, or whose bytes are missing from storage. Distinct from
/// <see cref="AdhocTaskNotFoundException"/> so façades (B5 gRPC / B6 REST)
/// can tell a missing photo apart from a missing task; both still map to
/// <c>NotFound</c>.
/// </summary>
public class AdhocTaskPhotoNotFoundException : Exception
{
    public int PhotoId { get; }

    public AdhocTaskPhotoNotFoundException(int photoId)
        : base($"Adhoc task photo {photoId} was not found.")
    {
        PhotoId = photoId;
    }
}
