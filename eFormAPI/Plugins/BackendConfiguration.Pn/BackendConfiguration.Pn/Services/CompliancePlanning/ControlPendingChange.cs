#nullable enable
using System.Text.Json;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>
/// A changed rhythm, group or name a rollout run left on a Running or Paused control (decision 8; the name since
/// René's ruling of 18 Dec), as <c>ControlTaskLink.PendingChange</c> holds it: JSON
/// <c>{ "repeatType", "repeatEvery", "workerTagId", "name", "text" }</c> (Task 9), which always fills every key (a
/// change written before the name waited has no "name"): what changed is what differs from the link's Written* values. A
/// PendingChange that is not such JSON (a failed create's message) is no pending change.
/// </summary>
internal sealed record ControlPendingChange(int? RepeatType, int? RepeatEvery, int? WorkerTagId, string Text,
    string? Name = null)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    internal bool HasRhythm => RepeatType is >= 1 and <= 4 && RepeatEvery is >= 1;

    internal bool HasGroup => WorkerTagId is > 0;

    internal bool HasName => !string.IsNullOrWhiteSpace(Name);

    /// <summary>The wanted Danish name differs from what the rollout last wrote on the link.</summary>
    internal bool NameDiffersFrom(ControlTaskLink link) =>
        HasName && !string.Equals(Name, link.WrittenName, System.StringComparison.Ordinal);

    /// <summary>The wanted rhythm differs from what the rollout last wrote on the link.</summary>
    internal bool RhythmDiffersFrom(ControlTaskLink link) =>
        HasRhythm && (RepeatType != link.WrittenRepeatType || RepeatEvery != link.WrittenRepeatEvery);

    /// <summary>The wanted group differs from what the rollout last wrote on the link.</summary>
    internal bool GroupDiffersFrom(ControlTaskLink link) => HasGroup && WorkerTagId != link.WrittenWorkerTagId;

    internal static ControlPendingChange? Parse(string? pendingChange)
    {
        if (string.IsNullOrWhiteSpace(pendingChange) || !pendingChange.TrimStart().StartsWith('{'))
        {
            return null;
        }

        try
        {
            var change = JsonSerializer.Deserialize<Wire>(pendingChange, Options);
            var parsed = change == null
                ? null
                : new ControlPendingChange(change.RepeatType, change.RepeatEvery, change.WorkerTagId, change.Text ?? "",
                    change.Name);
            return parsed is { HasRhythm: true } or { HasGroup: true } or { HasName: true } ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class Wire
    {
        public int? RepeatType { get; set; }
        public int? RepeatEvery { get; set; }
        public int? WorkerTagId { get; set; }
        public string? Text { get; set; }
        public string? Name { get; set; }
    }
}
