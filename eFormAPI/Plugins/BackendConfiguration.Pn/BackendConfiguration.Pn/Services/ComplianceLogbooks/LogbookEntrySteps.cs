#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>The envelope operation recorded once a create's values and comment are written.</summary>
    internal const string CreateOperation = "logbook_create";

    /// <summary>The envelope operation of an entry photo upload (its request_id).</summary>
    internal const string UploadOperation = "logbook_upload_photo";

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
