#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// An expected refusal of a compliance template request: an answer, not an error. It carries the HTTP status the
/// controller answers with and the localization keys (<see cref="ComplianceTemplateErrors"/>) of the reasons.
/// Nothing has been written when it is thrown.
/// </summary>
public sealed class ComplianceRequestException(int statusCode, IReadOnlyList<string> errorKeys)
    : Exception(string.Join(", ", errorKeys))
{
    public int StatusCode { get; } = statusCode;

    public IReadOnlyList<string> ErrorKeys { get; } = errorKeys;

    public static ComplianceRequestException BadRequest(IReadOnlyList<string> errorKeys) =>
        new(StatusCodes.Status400BadRequest, errorKeys);

    public static ComplianceRequestException BadRequest(string errorKey) => BadRequest([errorKey]);

    public static ComplianceRequestException NotFound(string errorKey) =>
        new(StatusCodes.Status404NotFound, [errorKey]);

    public static ComplianceRequestException Conflict(string errorKey) =>
        new(StatusCodes.Status409Conflict, [errorKey]);
}
