#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// The MariaDB named locks of Compliance: one per tenant for the "00. Logbøger" folder, and one per property that a
/// rollout run and "Anvend" in "Planlægning" both take, so the two never interleave on a property's controls.
/// </summary>
internal static class ComplianceNamedLocks
{
    /// <summary>
    /// Runs <paramref name="body"/> under the MariaDB named lock; false, with nothing run, when the lock is not had
    /// within <paramref name="timeoutSeconds"/>. GET_LOCK belongs to the connection, so the connection is held open
    /// from lock to release; a lock taken again inside (the folder lock inside the property lock) shares it.
    /// </summary>
    internal static async Task<bool> WithNamedLockAsync(DbContext dbContext, string lockName, int timeoutSeconds,
        Func<Task> body, CancellationToken ct)
    {
        await dbContext.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            var taken = (await dbContext.Database
                    .SqlQueryRaw<int?>("SELECT GET_LOCK({0}, {1}) AS `Value`", lockName, timeoutSeconds)
                    .ToListAsync(ct).ConfigureAwait(false))
                .SingleOrDefault();
            if (taken != 1)
            {
                return false;
            }

            try
            {
                await body().ConfigureAwait(false);
            }
            finally
            {
                // Not cancellable: a lock left behind would hold the others until the connection closes.
                await dbContext.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", [lockName], CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The tenant's database, the part of a lock name that keeps tenants on one server apart.</summary>
    internal static async Task<string> DatabaseNameAsync(DbContext dbContext, CancellationToken ct) =>
        (await dbContext.Database.SqlQueryRaw<string>("SELECT DATABASE() AS `Value`")
            .ToListAsync(ct).ConfigureAwait(false))
        .Single();

    /// <summary>MariaDB lock names are at most this long.</summary>
    private const int LockNameMaxLength = 64;

    private const string FolderLockPrefix = "crlog:";

    /// <summary>
    /// "crlog:&lt;database&gt;", or, when that is longer than MariaDB's 64 characters, "crlog:" and the first 32 hex
    /// characters of the SHA-256 of the database name (UTF-8), which is stable for the database.
    /// </summary>
    internal static string FolderLockNameFor(string database) => LockName(FolderLockPrefix, database);

    private const string PropertyLockPrefix = "crprop:";

    /// <summary>
    /// "crprop:&lt;database&gt;:&lt;property id&gt;", hashed as <see cref="FolderLockNameFor"/> when longer than 64
    /// characters: one lock per property of a tenant, so tenants on one server never block each other.
    /// </summary>
    internal static string PropertyLockNameFor(string database, int propertyId) =>
        LockName(PropertyLockPrefix, $"{database}:{propertyId}");

    private const string OfficeLockPrefix = "croffice:";

    /// <summary>
    /// "croffice:&lt;database&gt;:&lt;SDK case id&gt;", hashed as <see cref="FolderLockNameFor"/> when longer than 64
    /// characters: one lock per round "Udfør fra kontoret" registers, per tenant.
    /// </summary>
    internal static string OfficeLockNameFor(string database, int caseId) =>
        LockName(OfficeLockPrefix, $"{database}:{caseId}");

    private const string LogbookEntryLockPrefix = "crlbk:";

    /// <summary>
    /// "crlbk:&lt;database&gt;:&lt;entry id&gt;", hashed as <see cref="FolderLockNameFor"/> when longer than 64
    /// characters: one lock per logbook entry, serialising its create, photo attach and submit (L3).
    /// </summary>
    internal static string LogbookEntryLockNameFor(string database, int logbookEntryId) =>
        LockName(LogbookEntryLockPrefix, $"{database}:{logbookEntryId}");

    private const string MiljoetilsynLockPrefix = "crmt:";

    /// <summary>
    /// "crmt:&lt;database&gt;": one Miljøtilsyn setup write at a time (E3), hashed as <see cref="FolderLockNameFor"/>
    /// when longer than 64 characters.
    /// </summary>
    internal static string MiljoetilsynLockNameFor(string database) => LockName(MiljoetilsynLockPrefix, database);

    private static string LockName(string prefix, string key)
    {
        var name = prefix + key;
        if (name.Length <= LockNameMaxLength)
        {
            return name;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return prefix + Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

}
