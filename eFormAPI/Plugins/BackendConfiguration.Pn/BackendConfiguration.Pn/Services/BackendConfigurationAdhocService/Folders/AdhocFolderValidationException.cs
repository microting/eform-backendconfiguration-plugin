#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;

using System;

/// <summary>
/// A folder move the W11 rules refuse. <see cref="MessageKey"/> is a localization.json key; the REST façade shows
/// <c>string.Format(text, Args)</c> in the caller's language.
/// </summary>
public sealed class AdhocFolderValidationException(string messageKey, params object[] args) : Exception(messageKey)
{
    public const string IntoItself = "AdhocFolderIntoItself";
    public const string IntoOwnSubfolder = "AdhocFolderIntoOwnSubfolder";
    public const string TooDeep = "AdhocFolderTooDeep";

    public string MessageKey { get; } = messageKey;

    public object[] Args { get; } = args;
}
