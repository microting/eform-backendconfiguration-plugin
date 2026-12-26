#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Whose browser draft this is (N3, R12): the first 16 hex digits of SHA-256 over the tenant's database name and the
/// user. It only keeps the drafts of two users or tenants in one browser apart; it is no security boundary.
/// </summary>
public static class ComplianceDraftScope
{
    public static string For(DbContext db, int userId)
    {
        var raw = $"{db.Database.GetDbConnection().Database}:{userId}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
    }
}
