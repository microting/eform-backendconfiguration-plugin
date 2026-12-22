#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace BackendConfiguration.Pn.Hubs;

/// <summary>
/// Live-update hints for the mobile task list (package 10), mapped by the
/// plugin itself at <see cref="LiveHubContract.HubPath"/>; the contract is
/// <see cref="LiveHubContract"/> and docs/live-updates-hub-contract.md.
/// <para>
/// No [Authorize]: the host maps plugin endpoints without UseAuthorization,
/// so authorization metadata would fail every request (kanban's KanbanHub,
/// plan deviation 1). Each connection is authenticated in
/// <see cref="OnConnectedAsync"/> instead, with the host JWT (header, or
/// <c>?access_token=</c> for WebSockets) and the gRPC handlers' caller rules.
/// </para>
/// <para>
/// Two caller kinds: a worker (an SDK site) and, since package 11b, a web
/// user (signed in and active, no site). Groups: the worker's own site group,
/// joined on connect (a web connection joins none); one group per property,
/// joined through <see cref="JoinProperty"/> (the workers' rule, the same
/// property-access check as the gRPC Events calls) or
/// <see cref="JoinCalendarProperty"/> (the web calendar's rule). Group membership lives
/// only in <see cref="LiveConnectionRegistry"/> (no SignalR groups): hints are
/// sent to the connection ids it lists, so a revoke takes effect at once.
/// </para>
/// <para>
/// A connection ends when its token expires: JoinProperty refuses and aborts
/// it, and every publish first aborts the expired connections
/// (<see cref="Services.LiveNotifier.LiveNotifier"/>), so an expired token
/// receives no further hints. The client reconnects with a fresh token.
/// </para>
/// <para>
/// Adhoc live sync adds adhoc-only groups, never mixed with the eform ones
/// above: <see cref="JoinAdhocProperty"/> (a caller with a web adhoc role, group
/// <c>adhoc-property-{id}</c>) and <see cref="JoinAdhocSite"/> (a worker, group
/// <c>adhoc-site-{id}</c> for every live site of its login).
/// </para>
/// <para>Logs carry connection, user and site ids only (no email, no token).</para>
/// </summary>
public class BackendConfigurationHub(
    LiveHubAuthenticator authenticator,
    ILiveCallerResolver callers,
    ILivePropertyAccess propertyAccess,
    LiveConnectionRegistry registry,
    ILogger<BackendConfigurationHub> logger,
    ILiveCalendarPropertyAccess calendarAccess,
    ILiveAdhocPropertyAccess adhocAccess,
    ILiveCallerSites callerSites) : Hub
{
    internal const string UserIdKey = "backend-configuration.live.user-id";
    internal const string ValidUntilKey = "backend-configuration.live.valid-until";
    internal const string PrincipalKey = "backend-configuration.live.principal";
    internal const string AdhocSitesKey = "backend-configuration.live.adhoc-sites";

    /// <summary>
    /// Authenticates the connection. A refusal does not throw (SignalR would
    /// log every refused reconnect at Error with a stack trace): the caller
    /// gets <see cref="LiveHubContract.ServerMethods.Refused"/> with the code,
    /// then the connection is aborted, and the refusal is logged at
    /// Information. Order: token and expiry, then the per-user connection cap,
    /// and only then the database lookups of the caller.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        var auth = await authenticator.AuthenticateAsync(Context.User, Context.GetHttpContext());
        var userId = auth?.UserId;
        var validUntil = auth?.ValidUntil;
        if (userId is null || validUntil is null || validUntil <= registry.UtcNow)
        {
            await RefuseAsync(LiveHubContract.Errors.NotAuthenticated, userId);
            return;
        }

        if (!registry.TryConnect(Context.ConnectionId, userId.Value, validUntil.Value, Context.Abort,
                LiveHubLimits.MaxConnectionsPerUser))
        {
            await RefuseAsync(LiveHubContract.Errors.TooManyConnections, userId);
            return;
        }

        try
        {
            LiveCaller caller;
            try
            {
                caller = await callers.ResolveAsync(userId.Value);
            }
            catch (HubException e)
            {
                registry.Disconnected(Context.ConnectionId);
                await RefuseAsync(e.Message, userId);
                return;
            }

            registry.SetSite(Context.ConnectionId, caller.SdkSiteId);
            Context.Items[UserIdKey] = userId.Value;
            Context.Items[ValidUntilKey] = validUntil.Value;
            // The token's claims, for the adhoc join's role check (adhoc_enable, admin role).
            Context.Items[PrincipalKey] = auth!.Principal;
            if (caller.IsWorker)
            {
                registry.Joined(Context.ConnectionId, LiveHubContract.SiteGroup(caller.SdkSiteId));
            }

            await base.OnConnectedAsync();
            logger.LogDebug("Live hub: connection {ConnectionId} of user {UserId}, site {SdkSiteId}",
                Context.ConnectionId, caller.UserId, caller.SdkSiteId);
        }
        catch
        {
            // Unexpected failure: SignalR does not call OnDisconnectedAsync for a
            // connection whose OnConnectedAsync failed.
            registry.Disconnected(Context.ConnectionId);
            throw;
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Disconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>Tells the caller why (best effort), then closes the connection. Never logs the token.</summary>
    private async Task RefuseAsync(string code, int? userId)
    {
        logger.LogInformation("Live hub: refused connection {ConnectionId} of user {UserId}: {Code}",
            Context.ConnectionId, userId, code);
        try
        {
            // The base interface's Caller: the IHubCallerClients one is a default
            // interface member (ISingleClientProxy) that test doubles cannot stub.
            IHubCallerClients<IClientProxy> clients = Clients;
            await clients.Caller.SendAsync(LiveHubContract.ServerMethods.Refused, new RefusedMessage { Code = code });
        }
        catch (Exception e)
        {
            logger.LogDebug(e, "Live hub: could not send the refusal to {ConnectionId}", Context.ConnectionId);
        }

        Context.Abort();
    }

    /// <summary>
    /// Joins the property's group. Answers a <see cref="JoinPropertyResult"/>
    /// (code <see cref="LiveHubContract.Results.Ok"/> or one of
    /// <see cref="LiveHubContract.Errors"/>); only an unexpected fault throws.
    /// One refusal, <see cref="LiveHubContract.Errors.PropertyNotAvailable"/>,
    /// for a property that does not exist, is not the caller's, whose
    /// assignment was removed, a malformed id and a non-worker, so ids cannot
    /// be probed. The caller is resolved again (a worker resigned since
    /// connect is refused). An expired token is answered
    /// <see cref="LiveHubContract.Errors.NotAuthenticated"/> and the connection
    /// is closed.
    /// </summary>
    public Task<JoinPropertyResult> JoinProperty(string propertyId) =>
        JoinAsync(propertyId, propertyAccess.CanJoinPropertyAsync, LiveHubContract.PropertyGroup,
            LiveHubContract.PropertyGroupPrefix);

    /// <summary>Leaves the property's group. Idempotent; a malformed or unknown id is a no-op.</summary>
    public Task LeaveProperty(string propertyId)
    {
        if (TryParseId(propertyId, out var id))
            registry.Left(Context.ConnectionId, LiveHubContract.PropertyGroup(id));
        return Task.CompletedTask;
    }

    /// <summary>
    /// The web calendar's join (package 11b): the SAME property group as
    /// <see cref="JoinProperty"/> (the publishers send there), under the
    /// calendar's rule: any connected, active user, worker or web user, for any
    /// existing, non-removed property (<see cref="ILiveCalendarPropertyAccess"/>).
    /// Same result codes, same uniform refusal, same per-join checks (expiry,
    /// caller re-resolved, which re-checks <c>IsActive</c>), same cap and
    /// revoke-race guard as <see cref="JoinProperty"/>.
    /// </summary>
    public Task<JoinPropertyResult> JoinCalendarProperty(string propertyId) =>
        JoinAsync(propertyId, calendarAccess.CanJoinCalendarPropertyAsync, LiveHubContract.PropertyGroup,
            LiveHubContract.PropertyGroupPrefix);

    /// <summary>
    /// Leaves the property's group: one membership per (connection, property),
    /// however it was joined, so this is <see cref="LeaveProperty"/>.
    /// </summary>
    public Task LeaveCalendarProperty(string propertyId) => LeaveProperty(propertyId);

    /// <summary>
    /// Adhoc live sync: joins the property's ADHOC group
    /// (<see cref="LiveHubContract.AdhocPropertyGroup"/>), never eform's
    /// <c>property-{id}</c>. Any caller, worker logins included (a Leder on
    /// the web is usually also a worker: one login, so the hub cannot tell its
    /// web connection from its app one), for whom the web adhoc rule passes
    /// (<see cref="ILiveAdhocPropertyAccess"/>, read from the connection's
    /// token). Same result codes, per-join checks and
    /// revoke-race guard as <see cref="JoinProperty"/>; its own cap of
    /// <see cref="LiveHubLimits.MaxPropertyGroupsPerConnection"/> adhoc groups.
    /// </summary>
    public Task<JoinPropertyResult> JoinAdhocProperty(string propertyId) =>
        JoinAsync(propertyId, CanJoinAdhocPropertyAsync, LiveHubContract.AdhocPropertyGroup,
            LiveHubContract.AdhocPropertyGroupPrefix, RecordLoginSitesAsync);

    /// <summary>
    /// The login's live sites (server-side, <see cref="ILiveCallerSites"/>) plus
    /// the connection's own site, recorded on the connection: per-site adhoc
    /// revokes and the adhoc revoke-race guard match on this set.
    /// </summary>
    private async Task<IReadOnlyList<int>> RecordLoginSitesAsync(LiveCaller caller)
    {
        var sites = (await callerSites.GetLiveSiteIdsAsync(caller.UserId))
            .Append(caller.SdkSiteId).Where(site => site > 0).Distinct().Order().ToList();
        registry.SetLoginSites(Context.ConnectionId, sites);
        return sites;
    }

    /// <summary>Leaves the property's adhoc group. Idempotent; a malformed or unknown id is a no-op.</summary>
    public Task LeaveAdhocProperty(string propertyId)
    {
        if (TryParseId(propertyId, out var id))
            registry.Left(Context.ConnectionId, LiveHubContract.AdhocPropertyGroup(id));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Adhoc live sync, the app: joins <see cref="LiveHubContract.AdhocSiteGroup"/>
    /// for every live site of the caller's login (<see cref="ILiveCallerSites"/>,
    /// plus the connection's own site), so a login with several sites hears of
    /// tasks for any of them. Workers only; a web user gets
    /// <see cref="LiveHubContract.Errors.PropertyNotAvailable"/>. Same per-join
    /// checks as <see cref="JoinProperty"/> (expiry, caller re-resolved). Calling
    /// it again replaces the set with the login's current sites.
    /// </summary>
    public async Task<JoinPropertyResult> JoinAdhocSite()
    {
        var (caller, refusal) = await JoinCallerAsync();
        if (caller is null)
            return refusal!;
        if (!caller.IsWorker || registry.SiteOf(Context.ConnectionId) != caller.SdkSiteId)
            return Result(LiveHubContract.Errors.PropertyNotAvailable);

        // Read BEFORE resolving the sites: a site revoked between the lookup and
        // the add is undone below (as JoinAsync's revoke-race guard).
        var revocationStamp = registry.AdhocSiteRevocationStamp;
        var sites = (await RecordLoginSitesAsync(caller)).ToList();
        // Join the new set before leaving the old one, so no hint is missed in between.
        foreach (var site in sites)
            registry.Joined(Context.ConnectionId, LiveHubContract.AdhocSiteGroup(site));
        var revoked = sites.Where(site => registry.AdhocSiteRevokedSince(site, revocationStamp)).ToList();
        foreach (var site in revoked)
            registry.Left(Context.ConnectionId, LiveHubContract.AdhocSiteGroup(site));
        sites = sites.Except(revoked).ToList();
        foreach (var site in JoinedAdhocSites().Except(sites))
            registry.Left(Context.ConnectionId, LiveHubContract.AdhocSiteGroup(site));
        Context.Items[AdhocSitesKey] = sites;

        return Result(sites.Count > 0 ? LiveHubContract.Results.Ok : LiveHubContract.Errors.PropertyNotAvailable);
    }

    /// <summary>Leaves every adhoc site group <see cref="JoinAdhocSite"/> joined. Idempotent.</summary>
    public Task LeaveAdhocSite()
    {
        foreach (var site in JoinedAdhocSites())
            registry.Left(Context.ConnectionId, LiveHubContract.AdhocSiteGroup(site));
        Context.Items.Remove(AdhocSitesKey);
        return Task.CompletedTask;
    }

    private IReadOnlyList<int> JoinedAdhocSites() =>
        Context.Items.TryGetValue(AdhocSitesKey, out var item) && item is IReadOnlyList<int> sites ? sites : [];

    private Task<bool> CanJoinAdhocPropertyAsync(LiveCaller caller, int propertyId) =>
        Context.Items.TryGetValue(PrincipalKey, out var item) && item is ClaimsPrincipal principal
            ? adhocAccess.CanJoinAdhocPropertyAsync(caller, principal, propertyId)
            : Task.FromResult(false);

    /// <summary>
    /// The shared property join: expiry, caller, id, cap, the rule, and the
    /// revoke-race guard. <paramref name="groupOf"/> names the group and
    /// <paramref name="capPrefix"/> is what the cap counts (eform and adhoc
    /// property groups are capped separately). <paramref name="loginSitesOf"/>
    /// (adhoc only) gives the sites the revoke-race guard watches; without it,
    /// the connection's own site, as eform always did.
    /// </summary>
    private async Task<JoinPropertyResult> JoinAsync(string propertyId, Func<LiveCaller, int, Task<bool>> allowed,
        Func<int, string> groupOf, string capPrefix, Func<LiveCaller, Task<IReadOnlyList<int>>>? loginSitesOf = null)
    {
        var (caller, refusal) = await JoinCallerAsync();
        if (caller is null)
            return refusal!;

        if (!TryParseId(propertyId, out var id) || registry.SiteOf(Context.ConnectionId) != caller.SdkSiteId)
            return Result(LiveHubContract.Errors.PropertyNotAvailable);

        var group = groupOf(id);
        if (!registry.IsIn(Context.ConnectionId, group)
            && registry.CountGroups(Context.ConnectionId, capPrefix) >= LiveHubLimits.MaxPropertyGroupsPerConnection)
            return Result(LiveHubContract.Errors.TooManyProperties);

        // Read BEFORE the access check: a revoke between the check and the
        // add changes it, and the join is undone (kanban's KanbanHub.Join).
        var guardSites = loginSitesOf is null ? null : await loginSitesOf(caller);
        long Revocations() => guardSites is null
            ? registry.RevocationCount(caller.SdkSiteId, id)
            : registry.RevocationCount([..guardSites, caller.SdkSiteId], id);
        var revocationsBefore = Revocations();
        if (!await allowed(caller, id))
            return Result(LiveHubContract.Errors.PropertyNotAvailable);

        registry.Joined(Context.ConnectionId, group);
        if (Revocations() != revocationsBefore)
        {
            registry.Left(Context.ConnectionId, group);
            return Result(LiveHubContract.Errors.PropertyNotAvailable);
        }

        return Result(LiveHubContract.Results.Ok);
    }

    /// <summary>
    /// Every join's first checks: connected, token not expired (else the
    /// connection is aborted), and the caller resolved again (a disabled or
    /// resigned caller's connection is ended). Either the caller or the refusal.
    /// </summary>
    private async Task<(LiveCaller? Caller, JoinPropertyResult? Refusal)> JoinCallerAsync()
    {
        if (!Context.Items.TryGetValue(UserIdKey, out var item) || item is not int userId)
            return (null, Result(LiveHubContract.Errors.NotAuthenticated));
        if (Context.Items.TryGetValue(ValidUntilKey, out var until) && until is DateTimeOffset validUntil
            && validUntil <= registry.UtcNow)
        {
            // The client must reconnect with a fresh token.
            Context.Abort();
            return (null, Result(LiveHubContract.Errors.NotAuthenticated));
        }

        try
        {
            return (await callers.ResolveAsync(userId), null);
        }
        catch (HubException e)
        {
            // The caller is disabled, resigned or gone since connect (possibly in the
            // host's user admin, which revokes nothing itself): end the connection, so
            // it also stops receiving the groups it had joined.
            registry.Disconnected(Context.ConnectionId);
            Context.Items.Remove(UserIdKey);
            await RefuseAsync(e.Message, userId);
            return (null, Result(e.Message));
        }
    }

    private static JoinPropertyResult Result(string code) => new() { Code = code };

    /// <summary>A gRPC wire id: plain decimal digits, positive.</summary>
    private static bool TryParseId(string? value, out int id) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}
