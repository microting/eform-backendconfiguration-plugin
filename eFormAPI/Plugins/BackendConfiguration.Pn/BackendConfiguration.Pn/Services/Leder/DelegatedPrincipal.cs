#nullable enable
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformAngularFrontendBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.Leder;

/// <summary>
/// A partner advisor who opens a customer tenant from my.microting.com is signed in by the eForm host as a delegated
/// principal: role User, group "eForm users", a synthetic e-mail, and a UserLogins row with the provider below. The
/// advisor counts as a leder here. The delegate is recognised ONLY by that login row, never by e-mail domain or a null
/// PasswordHash, because those can be forged or shared with real logins.
/// </summary>
public static class DelegatedPrincipal
{
    /// <summary>
    /// Source of truth: ExternalLoginProviders.MyMicrotingDelegated in the eForm host (eFormAPI.Web); byte-identical.
    /// static readonly, not const, so the pin test is not constant-folded.
    /// </summary>
    public static readonly string DelegatedLoginProvider = "my.microting.com/delegated";

    /// <summary>True for an active login with a delegated-provider login row (one round trip).</summary>
    public static Task<bool> IsDelegatedPrincipalAsync(BaseDbContext db, int userId) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive &&
            db.UserLogins.Any(l => l.UserId == userId && l.LoginProvider == DelegatedLoginProvider));
}
