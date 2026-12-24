#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>GET adhoc/me (spec §17.1): who the web caller is to Adhoc.</summary>
public class AdhocMeModel
{
    public AdhocActorKind ActorKind { get; set; }
    public int? SiteId { get; set; }
    public int? UserId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>"owner" | "leader" | "adhoc" | "employee" | "none".</summary>
    public string Role { get; set; } = "none";

    /// <summary>Every live property for Owner/Web Adhoc; otherwise the leader and employee properties, sorted.</summary>
    public List<int> PropertyIds { get; set; } = [];

    /// <summary>The tenant zone (IANA id, spec §8): the web renders event times in it (H8).</summary>
    public string TimeZone { get; set; } = "";

    /// <summary>AdhocMinClientVersion (§10.5), or null when unset: the app prompts for an update below it.</summary>
    public string? MinClientVersion { get; set; }

    /// <summary>AdhocClientCutoffUtc (§10.5), or null when unset: from then on old builds get client_unsupported.</summary>
    public DateTime? ClientUnsupportedAfter { get; set; }

    /// <summary>AdhocLiveSyncEnabled: true = the client may join the adhoc live hub; false = keep polling.</summary>
    public bool LiveSync { get; set; }
}
