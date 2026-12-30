// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.InboundMail;

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

/// <summary>Request signature shared with the central inbound mail service (see the tenant-side spec).</summary>
public static class InboundMailSignature
{
    public const string Scheme = "HMAC-SHA256 ";

    public static string BodyHash(byte[] body) => Hex(SHA256.HashData(body));

    public static string Canonical(string method, string path, int customerNo, string requestId, string date, string bodyHash) =>
        $"{method.ToUpperInvariant()}\n{path}\n{customerNo.ToString(CultureInfo.InvariantCulture)}\n{requestId}\n{date}\n{bodyHash}";

    public static string Sign(string tenantKey, string canonical) =>
        Hex(HMACSHA256.HashData(Encoding.UTF8.GetBytes(tenantKey), Encoding.UTF8.GetBytes(canonical)));

    public static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
