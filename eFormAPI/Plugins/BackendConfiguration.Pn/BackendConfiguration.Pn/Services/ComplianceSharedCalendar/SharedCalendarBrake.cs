#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>
/// The public calendar's brake (spec section 5 "Brake"): <see cref="PerMinute"/> requests per client in a fixed
/// one-minute window, in process (so per pod). All public traffic comes through the ingress, so the client is the one
/// the host's trusted <c>X-Forwarded-For</c> walk finds (<see cref="ClientKey"/>, a copy of the host's
/// <c>LoginRateLimit.ClientKey</c>, which a plugin cannot reference), never the ingress itself. The table holds at
/// most <see cref="MaxClients"/> keys and drops the oldest window first.
/// </summary>
public sealed class SharedCalendarBrake
{
    internal const int PerMinute = 10;
    internal const int MaxClients = 10_000;

    /// <summary>The host's <c>LoginRateLimitOptions.DefaultTrustedProxies</c>: loopback plus RFC1918.</summary>
    internal static readonly string[] DefaultTrustedProxies =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly IReadOnlyList<IPNetwork> _trusted;
    private readonly int _forwardLimit;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<ClientWindow>> _byKey = new(StringComparer.Ordinal);

    /// <summary>The windows, oldest start first: a window that restarts is put last.</summary>
    private readonly LinkedList<ClientWindow> _byAge = new();

    /// <summary>
    /// Reads the host's <c>LoginRateLimit:TrustedProxies</c> (empty: <see cref="DefaultTrustedProxies"/>) and
    /// <c>LoginRateLimit:ForwardLimit</c> (default 1). A CIDR that does not parse throws, as the host refuses it at
    /// start-up.
    /// </summary>
    public SharedCalendarBrake(IConfiguration? configuration, TimeProvider clock)
    {
        var section = configuration?.GetSection("LoginRateLimit");
        _trusted = ReadTrustedProxies(section);
        _forwardLimit = ReadForwardLimit(section);
        _clock = clock;
    }

    /// <summary>The number of tracked windows (for tests).</summary>
    internal int TrackedClients
    {
        get
        {
            lock (_gate)
            {
                return _byKey.Count;
            }
        }
    }

    /// <summary>Counts the request of its client; false when the client already made <see cref="PerMinute"/>.</summary>
    public bool TryEnter(HttpContext context)
    {
        // The connection as it is now: the host's capture of the original one is private to the host. Only
        // Development rewrites it (UseForwardedHeaders), and then to the same client.
        var key = ClientKey(context.Connection.RemoteIpAddress, context.Request.Headers["X-Forwarded-For"].ToString(),
            _trusted, _forwardLimit);
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            while (_byAge.First is { } oldest && now - oldest.Value.Start >= Window)
            {
                Drop(oldest);
            }

            if (_byKey.TryGetValue(key, out var node))
            {
                if (node.Value.Count >= PerMinute)
                {
                    return false;
                }

                node.Value.Count++;
                return true;
            }

            if (_byKey.Count >= MaxClients)
            {
                Drop(_byAge.First!);
            }

            _byKey[key] = _byAge.AddLast(new ClientWindow(key, now) { Count = 1 });
            return true;
        }
    }

    /// <summary>
    /// The brake's key of a client: <paramref name="forwardedFor"/> is walked from the right while the current hop is
    /// a trusted proxy, at most <paramref name="forwardLimit"/> entries, so a proxy vouches only for the entry it wrote
    /// and entries a client put in front are never used. An unparsable entry stops the walk at the nearest hop known
    /// so far. IPv6 is keyed on its /64; an IPv4-mapped address as IPv4; no peer address as <c>"-"</c>.
    /// </summary>
    public static string ClientKey(IPAddress? peer, string? forwardedFor, IReadOnlyList<IPNetwork> trusted,
        int forwardLimit)
    {
        var client = Normalise(peer);
        if (client == null)
        {
            return "-";
        }

        if (string.IsNullOrWhiteSpace(forwardedFor))
        {
            return Key(client);
        }

        var entries = forwardedFor.Split(',');
        var hops = 0;
        var i = entries.Length - 1;
        while (i >= 0 && hops < forwardLimit && trusted.Any(n => n.Contains(client)))
        {
            var hop = Normalise(IPEndPoint.TryParse(entries[i].Trim(), out var endPoint) ? endPoint.Address : null);
            if (hop == null)
            {
                break;
            }

            client = hop;
            i--;
            hops++;
        }

        return Key(client);
    }

    private static IReadOnlyList<IPNetwork> ReadTrustedProxies(IConfigurationSection? section)
    {
        var configured = section?.GetSection("TrustedProxies").GetChildren().Select(x => x.Value)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList() ?? [];
        IEnumerable<string> cidrs = configured.Count > 0 ? configured : DefaultTrustedProxies;
        return cidrs
            .Select(x => IPNetwork.TryParse(x.Trim(), out var network)
                ? network
                : throw new FormatException($"LoginRateLimit:TrustedProxies has an invalid CIDR: '{x}'"))
            .ToList();
    }

    private static int ReadForwardLimit(IConfigurationSection? section) =>
        int.TryParse(section?["ForwardLimit"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit)
        && limit >= 1
            ? limit
            : 1;

    private void Drop(LinkedListNode<ClientWindow> node)
    {
        _byAge.Remove(node);
        _byKey.Remove(node.Value.Key);
    }

    private static IPAddress? Normalise(IPAddress? ip) => ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip;

    private static string Key(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetworkV6 || IPAddress.IsLoopback(ip))
        {
            return ip.ToString();
        }

        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private sealed class ClientWindow(string key, DateTimeOffset start)
    {
        public string Key { get; } = key;

        public DateTimeOffset Start { get; } = start;

        public int Count { get; set; }
    }
}
