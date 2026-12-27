#nullable enable
using System;
using Microsoft.AspNetCore.Http;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// C1 (rules 4c): which rules wire the calling app reads. An app announces it with the request header
/// <c>x-client-capabilities</c> (comma-separated tokens; unknown ones ignored). With <see cref="FieldRules2"/> it gets
/// the limit operators and the follow-up details (<c>FieldRuleWire</c> 5-8); without it, today's wire.
/// </summary>
internal static class ClientRules
{
    internal const string Header = "x-client-capabilities";

    /// <summary>The client token and the server capability (GetServerInfo) of C1.</summary>
    internal const string FieldRules2 = "field_rules_2";

    /// <summary>Whether the request announces <see cref="FieldRules2"/>. No request (a fixture, a job): false.</summary>
    internal static bool Announces(HttpContext? context)
    {
        if (context == null || !context.Request.Headers.TryGetValue(Header, out var values))
        {
            return false;
        }

        foreach (var value in values)
        {
            foreach (var token in (value ?? string.Empty).Split(',',
                         StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(token, FieldRules2, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
