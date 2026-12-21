/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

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
