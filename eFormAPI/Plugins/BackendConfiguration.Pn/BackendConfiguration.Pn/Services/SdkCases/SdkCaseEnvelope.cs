// Nullable annotations off, as in EventsGrpcService.cs where these types lived: the JSON shape is unchanged.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using BackendConfiguration.Pn.Services.GrpcServices;

namespace BackendConfiguration.Pn.Services.SdkCases;

/// <summary>
/// The JSON envelope in an SDK case's free-form <c>Custom</c> column: the worker's comment, the photo slots and the
/// contract-version-1 request-id records. Extracted from <c>EventsGrpcService</c> (L3) so the logbook entries write
/// the same shape; the Events RPCs use it unchanged.
/// </summary>
internal sealed class SdkCaseEnvelope
{
    // Nullable: SetComment with empty text clears the comment slot; a
    // null entry survives serialisation because of the null-handling
    // option below in the writer (System.Text.Json defaults omit nulls
    // only when explicitly opted in, but we accept the trailing null
    // here since the absence on read is what matters).
    [JsonPropertyName("event_comment")]
    public SdkCaseCommentBody EventComment { get; set; }

    [JsonPropertyName("event_photos")]
    public List<SdkCasePhotoBody> EventPhotos { get; set; }

    // Contract-version-1 request-id bookkeeping (EventsGrpcService.Contract.cs).
    // Omitted when unset so envelopes written by requests without a
    // request id stay byte-identical to what older servers wrote.
    [JsonPropertyName("completed_request_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string CompletedRequestId { get; set; }

    // Set while a request-id completion is between its case update and
    // the end of its bundled answers (see StampCompletionInFlight).
    [JsonPropertyName("completing_request_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string CompletingRequestId { get; set; }

    [JsonPropertyName("completing_ts_unix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CompletingTsUnix { get; set; }

    [JsonPropertyName("applied_requests")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SdkCaseAppliedRequest> AppliedRequests { get; set; }

    // L3: the entry_key of the logbook entry whose create finished on this case. Kept out of the bounded
    // applied_requests list so no number of photo uploads can evict it; never set on an event's case, so those
    // envelopes stay byte-identical.
    [JsonPropertyName("logbook_created_key")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string LogbookCreatedKey { get; set; }
}

internal sealed class SdkCaseCommentBody
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("ts_unix")]
    public long TsUnix { get; set; }
}

internal sealed class SdkCasePhotoBody
{
    [JsonPropertyName("slot")]
    public int Slot { get; set; }

    [JsonPropertyName("uploaded_data_id")]
    public int UploadedDataId { get; set; }

    [JsonPropertyName("ts_unix")]
    public long TsUnix { get; set; }

    [JsonPropertyName("content_type")]
    public string ContentType { get; set; } = string.Empty;

    // C1: a photo of the "Tilføj kommentar eller billede" row, on no field. Written only when true, so every other
    // envelope stays byte-identical.
    [JsonPropertyName("free")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Free { get; set; }
}

/// <summary>One remembered request id in the <c>Case.Custom</c> envelope.</summary>
internal sealed class SdkCaseAppliedRequest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("op")]
    public string Operation { get; set; } = string.Empty;

    // Operation-specific recorded result: the storage id for
    // upload_photo, the outcome for remove_photo, empty otherwise.
    [JsonPropertyName("result")]
    public string Result { get; set; } = string.Empty;

    [JsonPropertyName("ts_unix")]
    public long TsUnix { get; set; }
}

/// <summary>Reading and writing <see cref="SdkCaseEnvelope"/>, exactly as the Events RPCs always have.</summary>
internal static class SdkCaseEnvelopes
{
    /// <summary>How many applied-request records an envelope keeps (the oldest drop first).</summary>
    internal const int MaxAppliedRequests = 16;

    /// <summary>
    /// The parsed envelope of a <c>Case.Custom</c> string, or null when it is missing, empty or not in the expected
    /// shape (legacy free-form strings, garbage).
    /// </summary>
    internal static SdkCaseEnvelope TryParse(string customJson)
    {
        if (string.IsNullOrWhiteSpace(customJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SdkCaseEnvelope>(customJson);
        }
        catch (JsonException)
        {
            // Non-envelope / pre-existing free-form string — treat as empty.
            return null;
        }
    }

    /// <summary>
    /// The envelope as stored: an empty string (not <c>{}</c>) when it holds no comment, no photo and no request
    /// record, so a cleared case gets back its original empty value.
    /// </summary>
    internal static string SerializeOrEmpty(SdkCaseEnvelope envelope)
    {
        var hasComment = envelope.EventComment != null
            && !string.IsNullOrEmpty(envelope.EventComment.Text);
        var hasPhotos = envelope.EventPhotos is { Count: > 0 };
        // Request-id records keep the envelope alive; they are only ever
        // present when a contract-version-1 request wrote them.
        var hasRequestRecords = !string.IsNullOrEmpty(envelope.CompletedRequestId)
            || !string.IsNullOrEmpty(envelope.CompletingRequestId)
            || envelope.AppliedRequests is { Count: > 0 }
            || !string.IsNullOrEmpty(envelope.LogbookCreatedKey);
        if (!hasComment && !hasPhotos && !hasRequestRecords)
        {
            return string.Empty;
        }
        return JsonSerializer.Serialize(envelope);
    }

    internal static SdkCaseAppliedRequest FindAppliedRequest(SdkCaseEnvelope envelope, string requestId,
        string operation) =>
        envelope?.AppliedRequests?.LastOrDefault(r => r.Id == requestId && r.Operation == operation);

    /// <summary>Appends a record, dropping the oldest beyond <see cref="MaxAppliedRequests"/>.</summary>
    internal static void AddAppliedRequest(SdkCaseEnvelope envelope, string requestId, string operation, string result)
    {
        envelope.AppliedRequests ??= [];
        envelope.AppliedRequests.RemoveAll(r => r.Id == requestId && r.Operation == operation);
        envelope.AppliedRequests.Add(new SdkCaseAppliedRequest
        {
            Id = requestId,
            Operation = operation,
            Result = result,
            TsUnix = new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero).ToUnixTimeSeconds()
        });
        var excess = envelope.AppliedRequests.Count - MaxAppliedRequests;
        if (excess > 0)
        {
            envelope.AppliedRequests.RemoveRange(0, excess);
        }
    }
}
