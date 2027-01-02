#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using global::Grpc.Core;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>What CreateLogbookEntry does with an entry_key (L3).</summary>
public enum LogbookCreateDecision
{
    /// <summary>An unknown key: every step runs.</summary>
    New,

    /// <summary>Another site's key, or the same site's key for another property or logbook: ALREADY_EXISTS.</summary>
    KeyInUse,

    /// <summary>Every step is done (or the entry is submitted): the stored entry, replayed, nothing written.</summary>
    Replay,

    /// <summary>An earlier call stopped half-way: resume at the missing step.</summary>
    Resume
}

/// <summary>The entry state machine and the logbook etag (L3). Pure: no database.</summary>
public static class LogbookEntrySteps
{
    /// <summary>The longest entry_key (the ClientKey column).</summary>
    public const int MaxKeyLength = 64;

    /// <summary>The envelope operation of an entry photo upload (its request_id).</summary>
    internal const string UploadOperation = "logbook_upload_photo";

    /// <summary>
    /// The most photos one entry takes. No number in the spec (my call): the envelope's request-id window
    /// (<see cref="SdkCases.SdkCaseEnvelopes.MaxAppliedRequests"/>), so every upload's request_id stays replayable.
    /// </summary>
    internal const int MaxPhotosPerEntry = SdkCases.SdkCaseEnvelopes.MaxAppliedRequests;

    /// <summary>The earliest client time accepted (2020-01-01 UTC); earlier is a broken clock or a forged value.</summary>
    internal static readonly DateTime MinClientTime = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>How far ahead of the server a client clock may run; later is refused, closer is clamped to now.</summary>
    internal static readonly TimeSpan MaxClientClockAhead = TimeSpan.FromDays(1);

    /// <summary>
    /// A client's <c>*_ts_unix</c> as a UTC time: null for 0 (not sent); INVALID_ARGUMENT before
    /// <see cref="MinClientTime"/> or more than <see cref="MaxClientClockAhead"/> after <paramref name="nowUtc"/>;
    /// a time after now is clamped to now, as CompleteEvent clamps its done-at.
    /// </summary>
    internal static DateTime? ClientTime(long tsUnix, DateTime nowUtc, string name)
    {
        if (tsUnix == 0)
        {
            return null;
        }

        var min = new DateTimeOffset(MinClientTime).ToUnixTimeSeconds();
        var max = new DateTimeOffset(nowUtc + MaxClientClockAhead).ToUnixTimeSeconds();
        if (tsUnix < min || tsUnix > max)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"{name} is outside the accepted range."));
        }

        var at = DateTimeOffset.FromUnixTimeSeconds(tsUnix).UtcDateTime;
        return at > nowUtc ? nowUtc : at;
    }

    /// <summary>
    /// LB-G5: whether an upload is a free photo (<c>free</c> with field_id 0) rather than a field's. <c>free</c> with a
    /// field, or field_id 0 without <c>free</c>, is INVALID_ARGUMENT.
    /// </summary>
    internal static bool FreePhoto(bool free, int fieldId)
    {
        if (free != (fieldId == 0))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "A free photo is sent with field_id 0 and free; a field photo names its field."));
        }

        return free;
    }

    /// <param name="existing">The entry with the key, in any state; null when the key is unknown.</param>
    /// <param name="createDone">The entry's case records the create (its values and comment are written).</param>
    public static LogbookCreateDecision Decide(LogbookEntry? existing, int sdkSiteId, int propertyId,
        int controlTemplateId, bool createDone)
    {
        if (existing == null)
        {
            return LogbookCreateDecision.New;
        }

        if (existing.SdkSiteId != sdkSiteId || existing.PropertyId != propertyId ||
            existing.ControlTemplateId != controlTemplateId)
        {
            return LogbookCreateDecision.KeyInUse;
        }

        return existing.State == LogbookEntryState.Submitted ||
               (existing.MicrotingSdkCaseId > 0 && createDone)
            ? LogbookCreateDecision.Replay
            : LogbookCreateDecision.Resume;
    }

    /// <summary>
    /// The logbook's etag: changes when the template row is saved (its version and time) or when what the wire
    /// sends of its form changes (the rule stamp, <c>IControlFormFields.ReadRuleStampsAsync</c>).
    /// </summary>
    public static string Etag(int controlTemplateId, int templateVersion, DateTime? templateUpdatedAt, string? ruleStamp)
    {
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{controlTemplateId}|{templateVersion}|{templateUpdatedAt?.Ticks}|{ruleStamp}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
