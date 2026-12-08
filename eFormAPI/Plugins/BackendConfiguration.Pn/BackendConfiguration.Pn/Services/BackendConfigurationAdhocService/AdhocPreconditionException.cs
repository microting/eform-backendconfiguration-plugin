namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// A write refused because the task is not in a state that allows it. <see cref="Reason"/> is one of
/// "invalid_transition", "edit_conflict", "client_unsupported". gRPC answers FAILED_PRECONDITION with the reason as
/// detail; REST answers success=false with the reason as message.
/// </summary>
public sealed class AdhocPreconditionException(string reason) : Exception(reason)
{
    public const string InvalidTransition = "invalid_transition";
    public const string EditConflict = "edit_conflict";
    public const string ClientUnsupported = "client_unsupported";

    public string Reason { get; } = reason;
}
