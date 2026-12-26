#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;

/// <summary>
/// Body of POST adhoc/admin/follow-ups (phase 6): a follow-up task from an inspection in the M6 control module.
/// A repeat with the same <see cref="SourceRef"/> answers with the task the first call made.
/// </summary>
public sealed class AdhocFollowUpCreateModel
{
    /// <summary>The inspection's reference; at most 64 characters.</summary>
    public string SourceRef { get; set; } = "";

    public int PropertyId { get; set; }

    public string Title { get; set; } = "";

    public string? Description { get; set; }

    public List<AdhocFollowUpPhotoModel> Photos { get; set; } = [];

    /// <summary>
    /// Optional: the site the follow-up is sent to at once. It must be a live worker of the property; the task then
    /// starts as New (not Til fordeling) and the worker gets the Assigned push of a normal create.
    /// </summary>
    public int? AssigneeSiteId { get; set; }

    /// <summary>Optional: the tenant-local deadline date, written as an ordinary create writes it.</summary>
    public DateOnly? DeadlineDate { get; set; }

    /// <summary>Optional: who created it (1..250 characters after trim); null keeps "Kontrol i AppM6".</summary>
    public string? CreatorName { get; set; }

    /// <summary>
    /// Optional: a worker group (tag) the follow-up is sent to. It must have a live member on the property; the task
    /// then starts as New with one group assignment and the group's members get the Assigned push of a web create
    /// with a group. Null keeps today's behaviour.
    /// </summary>
    public int? WorkerTagId { get; set; }

    /// <summary>Optional: true marks the task urgent; false or null keeps the default.</summary>
    public bool? Urgent { get; set; }

    /// <summary>
    /// Optional (6c): the shared area of the control (a live, open area of the property). The task's area is that
    /// area's Adhoc area: its twin while the shared-areas switch is on, else the property's Adhoc area of that name.
    /// Null keeps today's behaviour (no area).
    /// </summary>
    public int? PropertyLocationId { get; set; }
}

/// <summary>One photo of a follow-up: JPEG or PNG bytes (base64 in JSON).</summary>
public sealed class AdhocFollowUpPhotoModel
{
    public string ContentType { get; set; } = "";

    public byte[] Content { get; set; } = [];
}
