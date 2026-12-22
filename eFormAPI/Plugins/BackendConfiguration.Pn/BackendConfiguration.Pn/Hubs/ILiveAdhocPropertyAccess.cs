#nullable enable
using System.Security.Claims;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Hubs;

/// <summary>
/// Who may join a property's adhoc group through <c>JoinAdhocProperty</c>
/// (adhoc live sync). Separate from <see cref="ILivePropertyAccess"/> and
/// <see cref="ILiveCalendarPropertyAccess"/>: the adhoc rule is the web user's
/// adhoc role, read from the connection's token (<paramref name="principal"/>).
/// </summary>
public interface ILiveAdhocPropertyAccess
{
    Task<bool> CanJoinAdhocPropertyAsync(LiveCaller caller, ClaimsPrincipal principal, int propertyId);
}
