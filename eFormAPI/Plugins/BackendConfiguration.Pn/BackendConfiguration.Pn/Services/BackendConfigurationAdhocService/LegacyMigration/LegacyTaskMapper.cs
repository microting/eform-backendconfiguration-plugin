#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>Legacy family to Adhoc rows, design §6.2. Pure: no database, no clock, no I/O.</summary>
public static class LegacyTaskMapper
{
    public const string TitleFallback = "Opgave fra Opgavestyring";
    public const string OrderedComment = "Status i Opgavestyring: Bestilt";
    public const string AwaitingComment = "Status i Opgavestyring: Afventer";
    public const string CreatedByTextPrefix = "Oprettet af (tekst): ";
    public const int MaxTitleLength = 80;

    /// <summary>The comment author name for the two system comments.</summary>
    public const string SystemAuthor = "Opgavestyring";

    private static string KeyPrefix(Guid groupId) => "legacy:" + groupId;

    public static string ClientRequestId(Guid groupId) => KeyPrefix(groupId);

    public static AdhocTaskDraft Map(LegacyFamily family, LegacyLookups lookups)
    {
        var leading = family.Leading;
        var root = family.Root;
        var groupId = family.GroupId;
        var description = CleanDescription(leading.Description);
        var title = TitleFrom(TitleSource(leading.Description));
        var completed = leading.CaseStatusesEnum == CaseStatusesEnum.Completed;
        var createdByWorker = leading.CreatedBySdkSiteId is > 0;
        var createdBySiteId = createdByWorker ? leading.CreatedBySdkSiteId : null;
        var completedBySite = leading.UpdatedBySdkSiteId is > 0 ? leading.UpdatedBySdkSiteId : null;

        var task = new AdhocTaskEntity
        {
            Title = title,
            Description = description,
            Urgent = leading.Priority?.Trim() == "1",
            PropertyId = leading.PropertyWorker.PropertyId,
            Status = completed ? AdhocTaskStatus.Done : AdhocTaskStatus.InProgress,
            Completed = completed,
            CompletedAt = completed ? leading.UpdatedAt : null,
            CompletedByKind = completed ? ActorKindFor(completedBySite) : AdhocActorKind.Worker,
            CompletedByWorkerId = completed ? completedBySite : null,
            CompletedByName = completed ? leading.LastUpdatedByName : null,
            CreatedAt = leading.CaseInitiated,
            CreatedByKind = createdByWorker ? AdhocActorKind.Worker : AdhocActorKind.User,
            CreatedByWorkerId = createdBySiteId ?? 0,
            CreatedByEformUserId = createdByWorker ? null : root.CreatedByUserId,
            CreatedByName = leading.CreatedByName,
            Source = AdhocTaskSource.Legacy,
            SourceRef = groupId.ToString(),
            ClientRequestId = ClientRequestId(groupId),
        };

        var (assignments, unresolved) = ResolveAssignee(leading, lookups);
        var comments = BuildComments(leading, groupId);
        var events = BuildEvents(family, createdByWorker, createdBySiteId, completedBySite, completed);
        var area = string.IsNullOrWhiteSpace(leading.SelectedAreaName) ? null : leading.SelectedAreaName.Trim();

        return new AdhocTaskDraft(task, assignments, events, comments, area, family.UploadedDataIds, leading.Id,
            unresolved, family.HadDuplicateLeading);
    }

    private static AdhocActorKind ActorKindFor(int? siteId) =>
        siteId is > 0 ? AdhocActorKind.Worker : AdhocActorKind.System;

    /// <summary>For the title only, a closing div ends a line: "&lt;div&gt;a&lt;/div&gt;&lt;div&gt;b&lt;/div&gt;" gives "a".</summary>
    private static string TitleSource(string? description) =>
        (description ?? string.Empty).Replace("</div>", "\n").Replace("<div>", "");

    /// <summary>The legacy description cleaned like GetTaskById does: the div markup stripped, then trimmed.</summary>
    public static string CleanDescription(string? description) =>
        (description ?? string.Empty).Replace("<div>", "").Replace("</div>", "").Trim();

    /// <summary>First non-blank line, cut at <see cref="MaxTitleLength"/> on a word boundary; the fallback when empty.</summary>
    public static string TitleFrom(string cleanedDescription)
    {
        var firstLine = Regex.Split(cleanedDescription, @"\r\n|\r|\n|<br\s*/?>", RegexOptions.IgnoreCase)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);
        if (firstLine == null)
        {
            return TitleFallback;
        }

        if (firstLine.Length <= MaxTitleLength)
        {
            return firstLine;
        }

        var cut = firstLine[..MaxTitleLength];
        if (!char.IsWhiteSpace(firstLine[MaxTitleLength]))
        {
            var lastSpace = cut.LastIndexOf(' ');
            if (lastSpace > 0)
            {
                cut = cut[..lastSpace];
            }
        }

        return cut.TrimEnd();
    }

    private static (List<AdhocTaskAssignment> Assignments, bool Unresolved) ResolveAssignee(WorkorderCase leading,
        LegacyLookups lookups)
    {
        int? siteId = leading.AssignedToSdkSiteId is > 0 ? leading.AssignedToSdkSiteId : null;
        if (siteId == null && !string.IsNullOrEmpty(leading.LastAssignedToName)
                           && lookups.SiteIdByName.TryGetValue(leading.LastAssignedToName, out var byName))
        {
            siteId = byName;
        }

        if (siteId != null)
        {
            return ([new AdhocTaskAssignment { WorkerId = siteId.Value }], false);
        }

        var hadAssignee = !string.IsNullOrWhiteSpace(leading.LastAssignedToName);
        return ([], hadAssignee);
    }

    private static List<AdhocTaskComment> BuildComments(WorkorderCase leading, Guid groupId)
    {
        var comments = new List<AdhocTaskComment>();
        var statusText = leading.CaseStatusesEnum switch
        {
            CaseStatusesEnum.Ordered => OrderedComment,
            CaseStatusesEnum.Awaiting => AwaitingComment,
            _ => null,
        };
        if (statusText != null)
        {
            comments.Add(SystemComment(statusText, $"{KeyPrefix(groupId)}:status"));
        }

        var text = leading.CreatedByText?.Trim();
        if (!string.IsNullOrEmpty(text) && text != leading.CreatedByName?.Trim())
        {
            comments.Add(SystemComment(CreatedByTextPrefix + text, $"{KeyPrefix(groupId)}:createdby"));
        }

        return comments;
    }

    private static AdhocTaskComment SystemComment(string text, string requestId) => new()
    {
        Text = text,
        AuthorKind = AdhocActorKind.System,
        AuthorWorkerId = 0,
        AuthorName = SystemAuthor,
        ClientRequestId = requestId,
    };

    private static List<AdhocTaskEvent> BuildEvents(LegacyFamily family, bool createdByWorker, int? createdBySiteId,
        int? completedBySite, bool completed)
    {
        var leading = family.Leading;
        var payload = JsonSerializer.Serialize(new
        {
            legacyLeadingCaseId = leading.Id,
            groupId = family.GroupId,
            priority = leading.Priority,
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var events = new List<AdhocTaskEvent>
        {
            new()
            {
                Type = AdhocEventType.Created,
                ActorKind = createdByWorker ? AdhocActorKind.Worker : AdhocActorKind.User,
                ActorSiteId = createdBySiteId,
                ActorUserId = createdByWorker ? null : family.Root.CreatedByUserId,
                ActorName = leading.CreatedByName,
                OccurredAt = leading.CaseInitiated,
                Channel = createdByWorker ? AdhocChannel.App : AdhocChannel.Web,
                PayloadJson = payload,
            },
        };

        events.AddRange(family.OlderGenerations.Select(older => new AdhocTaskEvent
        {
            Type = AdhocEventType.Edited,
            ActorKind = ActorKindFor(older.UpdatedBySdkSiteId),
            ActorSiteId = older.UpdatedBySdkSiteId is > 0 ? older.UpdatedBySdkSiteId : null,
            ActorName = older.LastUpdatedByName,
            OccurredAt = older.UpdatedAt ?? older.CaseInitiated,
            Channel = AdhocChannel.System,
            PayloadJson = payload,
        }));

        if (completed)
        {
            events.Add(new AdhocTaskEvent
            {
                Type = AdhocEventType.Completed,
                ActorKind = ActorKindFor(completedBySite),
                ActorSiteId = completedBySite,
                ActorName = leading.LastUpdatedByName,
                OccurredAt = leading.UpdatedAt ?? leading.CaseInitiated,
                Channel = AdhocChannel.System,
                PayloadJson = payload,
            });
        }

        return events;
    }
}
