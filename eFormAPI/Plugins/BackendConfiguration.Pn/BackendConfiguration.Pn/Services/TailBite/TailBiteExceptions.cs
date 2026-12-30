// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

public abstract class TailBiteException(string m, Exception? inner = null) : Exception(m, inner);
public class TailBiteNotFoundException(string m) : TailBiteException(m)
{
    /// <summary>
    /// The one refusal for a photo the caller may not see, whatever the reason, so a photo method cannot be used to probe
    /// which photo uuids exist.
    /// </summary>
    public static TailBiteNotFoundException PhotoNotFound() => new("Photo not found.");
}

public class TailBiteForbiddenException(string m) : TailBiteException(m)
{
    /// <summary>
    /// The one message for a missing id and for an id the caller may not use, so a manager method cannot be used to
    /// probe which ids exist.
    /// </summary>
    public const string NotFoundOrNoAccess = "Not found or no access.";

    public static TailBiteForbiddenException NoAccess() => new(NotFoundOrNoAccess);
}

public class TailBiteValidationException(string m) : TailBiteException(m);

public class TailBiteConflictException : TailBiteException
{
    public TailBiteConflictException(string m) : base(m) { }
    public TailBiteConflictException(string m, Exception inner) : base(m, inner) { }
}

/// <summary>
/// A rename or move of an area another module also uses: that happens under "Compliance (ny)" › "Områder" (spec §2).
/// </summary>
public class TailBiteSharedAreaException : TailBiteConflictException
{
    public TailBiteSharedAreaException(IReadOnlyList<LocationModule> modules) : this(Ordered(modules)) { }

    private TailBiteSharedAreaException(List<LocationModule> ordered) : base(MessageFor(ordered)) => Modules = ordered;

    /// <summary>The other modules, once each, in enum order.</summary>
    public IReadOnlyList<LocationModule> Modules { get; }

    /// <summary>A module's name as the screens show it.</summary>
    public static string ModuleName(LocationModule module) => module switch
    {
        LocationModule.Compliance => "Compliance",
        LocationModule.TailBite => "Halebid",
        LocationModule.Chemicals => "Kemi",
        LocationModule.Adhoc => "Adhoc",
        LocationModule.TankTasks => "Flydelag",
        _ => module.ToString()
    };

    private static List<LocationModule> Ordered(IEnumerable<LocationModule> modules) => modules.Distinct().Order().ToList();

    private static string MessageFor(IEnumerable<LocationModule> modules) =>
        $"The area is also used in {string.Join(", ", modules.Select(ModuleName))}. Rename or delete it under Compliance (ny) › Områder.";
}
