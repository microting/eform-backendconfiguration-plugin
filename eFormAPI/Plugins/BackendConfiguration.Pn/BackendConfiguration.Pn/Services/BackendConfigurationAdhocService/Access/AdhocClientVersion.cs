#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System;
using System.Globalization;

/// <summary>
/// The flutter-adhoc build in <c>x-adhoc-client-version</c>: <c>"major.minor.patch"</c> with an optional
/// <c>"+build"</c>, compared as a 4-tuple (a missing build is 0). Decision J13.
/// </summary>
public readonly record struct AdhocClientVersion(int Major, int Minor, int Patch, int Build)
    : IComparable<AdhocClientVersion>
{
    /// <summary>
    /// The first flutter-adhoc release that sends the header; the default of
    /// <see cref="AdhocSettings.FirstUpgradedClientVersionName"/>.
    /// </summary>
    public const string FirstM6Release = "2.0.0";

    /// <summary><see cref="FirstM6Release"/>, parsed once.</summary>
    public static readonly AdhocClientVersion FirstM6ReleaseVersion =
        TryParse(FirstM6Release, out var first) ? first : throw new InvalidOperationException(FirstM6Release);

    /// <summary>Parses <c>"1.2.3"</c> or <c>"1.2.3+45"</c> (surrounding blanks ignored); anything else is false.</summary>
    public static bool TryParse(string? raw, out AdhocClientVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        var build = 0;
        var plus = text.IndexOf('+');
        if (plus >= 0)
        {
            if (!TryPart(text[(plus + 1)..], out build))
            {
                return false;
            }

            text = text[..plus];
        }

        var parts = text.Split('.');
        if (parts.Length != 3 || !TryPart(parts[0], out var major) || !TryPart(parts[1], out var minor)
            || !TryPart(parts[2], out var patch))
        {
            return false;
        }

        version = new AdhocClientVersion(major, minor, patch, build);
        return true;
    }

    /// <summary>
    /// J13: true only when <paramref name="minVersion"/> parses, <paramref name="cutoffUtc"/> is set and has passed,
    /// and <paramref name="clientVersion"/> is missing, unparsable or below the minimum.
    /// </summary>
    public static bool IsUnsupported(string? clientVersion, string? minVersion, DateTime? cutoffUtc, DateTime nowUtc)
    {
        if (cutoffUtc is not { } cutoff || nowUtc < cutoff || !TryParse(minVersion, out var min))
        {
            return false;
        }

        return IsBelow(clientVersion, min);
    }

    /// <summary>A missing or unparsable version is below every minimum. Also the Regler tab's install count (J14).</summary>
    public static bool IsBelow(string? clientVersion, AdhocClientVersion min) =>
        !TryParse(clientVersion, out var version) || version.CompareTo(min) < 0;

    public int CompareTo(AdhocClientVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        return c != 0 ? c : Build.CompareTo(other.Build);
    }

    private static bool TryPart(string part, out int value) =>
        int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
