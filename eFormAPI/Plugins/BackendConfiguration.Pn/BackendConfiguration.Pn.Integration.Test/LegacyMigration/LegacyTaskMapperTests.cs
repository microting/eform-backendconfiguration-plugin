#nullable enable
using System.Text.Json;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

[TestFixture]
public class LegacyTaskMapperTests
{
    private static readonly Guid Group = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTime Initiated = new(2026, 10, 1, 8, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime Updated = new(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly LegacyLookups NoNames = new(new Dictionary<string, int>(), "Europe/Copenhagen");

    private static WorkorderCase Row(int id = 100, CaseStatusesEnum status = CaseStatusesEnum.Ongoing,
        string? description = "Fix the gate", string? priority = "3", int propertyId = 7, int propertyWorkerId = 70) =>
        new()
        {
            Id = id,
            GroupId = Group,
            CaseStatusesEnum = status,
            Description = description,
            Priority = priority,
            CaseInitiated = Initiated,
            UpdatedAt = Updated,
            LeadingCase = true,
            CreatedByName = "Jane Doe",
            LastUpdatedByName = "John Roe",
            PropertyWorkerId = propertyWorkerId,
            PropertyWorker = new PropertyWorker { Id = propertyWorkerId, PropertyId = propertyId, WorkerId = 5 },
        };

    private static LegacyFamily Family(WorkorderCase leading, WorkorderCase? root = null,
        IReadOnlyList<WorkorderCase>? older = null, IReadOnlyList<int>? photos = null, bool duplicate = false) =>
        new(Group, leading, root ?? leading, older ?? [], photos ?? [], duplicate, leading.Id);

    private static AdhocTaskDraft Map(WorkorderCase leading, LegacyLookups? lookups = null, WorkorderCase? root = null,
        IReadOnlyList<WorkorderCase>? older = null) =>
        LegacyTaskMapper.Map(Family(leading, root, older), lookups ?? NoNames);

    [Test]
    public void Identifiers_AreLegacySourceGroupIdAndRequestId()
    {
        var t = Map(Row()).Task;

        Assert.That(t.Source, Is.EqualTo(AdhocTaskSource.Legacy));
        Assert.That(t.SourceRef, Is.EqualTo(Group.ToString()));
        Assert.That(t.ClientRequestId, Is.EqualTo("legacy:" + Group));
        Assert.That(t.CreatedAt, Is.EqualTo(Initiated));
    }

    [TestCase("Fix the gate\nSecond line", "Fix the gate")]
    [TestCase("<div>Fix the gate</div><div>more</div>", "Fix the gate")]
    [TestCase("\n\n  Leaky tap  \nrest", "Leaky tap")]
    public void Title_IsTheFirstCleanedLine(string description, string title)
    {
        Assert.That(Map(Row(description: description)).Task.Title, Is.EqualTo(title));
    }

    [Test]
    public void Title_IsCutAtEightyCharactersOnAWordBoundary()
    {
        var words = string.Join(' ', Enumerable.Repeat("gateposts", 12)); // 12*9 + 11 = 119 chars
        var title = Map(Row(description: words)).Task.Title;

        Assert.That(title, Is.EqualTo(string.Join(' ', Enumerable.Repeat("gateposts", 8)))); // 79 chars, not mid-word
        Assert.That(title.Length, Is.LessThanOrEqualTo(80));
    }

    [Test]
    public void Title_OfOneLongWordIsCutHardAtEighty()
    {
        Assert.That(Map(Row(description: new string('x', 120))).Task.Title, Has.Length.EqualTo(80));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   \n  ")]
    [TestCase("<div></div>")]
    public void EmptyDescription_GivesTheFallbackTitle_AndAnEmptyNotNullDescription(string? description)
    {
        var t = Map(Row(description: description)).Task;

        Assert.That(t.Title, Is.EqualTo("Opgave fra Opgavestyring"));
        Assert.That(t.Description, Is.EqualTo(string.Empty));
    }

    [Test]
    public void DivMarkup_IsOnlyALineBreakForTheTitle_TheDescriptionJustLosesTheTags()
    {
        var t = Map(Row(description: "<div>a</div><div>b</div>")).Task;

        Assert.That(t.Title, Is.EqualTo("a"));
        Assert.That(t.Description, Is.EqualTo("ab"));
    }

    [Test]
    public void Description_IsCleanedOfDivMarkup()
    {
        Assert.That(Map(Row(description: "<div>Fix</div> the gate")).Task.Description, Is.EqualTo("Fix the gate"));
    }

    [TestCase("1", true)]
    [TestCase("2", false)]
    [TestCase("3", false)]
    [TestCase("4", false)]
    [TestCase("0", false)]
    [TestCase(null, false)]
    public void Priority_OnlyOneIsUrgent(string? priority, bool urgent)
    {
        Assert.That(Map(Row(priority: priority)).Task.Urgent, Is.EqualTo(urgent));
    }

    [Test]
    public void Priority_OriginalValueIsInTheCreatedEventPayload()
    {
        var draft = Map(Row(priority: "4", id: 321));

        using var json = JsonDocument.Parse(draft.Events.Single(e => e.Type == AdhocEventType.Created).PayloadJson);
        Assert.That(json.RootElement.GetProperty("priority").GetString(), Is.EqualTo("4"));
        Assert.That(json.RootElement.GetProperty("legacyLeadingCaseId").GetInt32(), Is.EqualTo(321));
        Assert.That(json.RootElement.GetProperty("groupId").GetGuid(), Is.EqualTo(Group));
    }

    [Test]
    public void Ongoing_IsInProgress_WithNoStatusComment()
    {
        var d = Map(Row(status: CaseStatusesEnum.Ongoing));

        Assert.That(d.Task.Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That(d.Task.Completed, Is.False);
        Assert.That(d.Comments, Is.Empty);
    }

    [TestCase(CaseStatusesEnum.Ordered, "Status i Opgavestyring: Bestilt")]
    [TestCase(CaseStatusesEnum.Awaiting, "Status i Opgavestyring: Afventer")]
    public void OrderedAndAwaiting_AreInProgress_PlusAStatusComment(CaseStatusesEnum status, string text)
    {
        var d = Map(Row(status: status));

        Assert.That(d.Task.Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That(d.Comments.Select(c => c.Text), Is.EqualTo(new[] { text }));
        Assert.That(d.Comments[0].AuthorKind, Is.EqualTo(AdhocActorKind.System));
    }

    [Test]
    public void Completed_IsDone_WithCompletionFieldsFromTheLeadingRow()
    {
        var leading = Row(status: CaseStatusesEnum.Completed);
        leading.UpdatedBySdkSiteId = 88;

        var d = Map(leading);

        Assert.That(d.Task.Status, Is.EqualTo(AdhocTaskStatus.Done));
        Assert.That(d.Task.Completed, Is.True);
        Assert.That(d.Task.CompletedAt, Is.EqualTo(Updated));
        Assert.That(d.Task.CompletedByName, Is.EqualTo("John Roe"));
        Assert.That(d.Task.CompletedByWorkerId, Is.EqualTo(88));
        Assert.That(d.Events.Select(e => e.Type), Does.Contain(AdhocEventType.Completed));
    }

    [Test]
    public void OpenTask_HasNoCompletionFields()
    {
        var t = Map(Row()).Task;

        Assert.That(t.CompletedAt, Is.Null);
        Assert.That(t.CompletedByName, Is.Null);
        Assert.That(t.CompletedByWorkerId, Is.Null);
    }

    [Test]
    public void DeviceRow_IsCreatedByAWorker()
    {
        var leading = Row();
        leading.CreatedBySdkSiteId = 42;

        var t = Map(leading).Task;

        Assert.That(t.CreatedByKind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(t.CreatedByWorkerId, Is.EqualTo(42));
        Assert.That(t.CreatedByEformUserId, Is.Null);
        Assert.That(t.CreatedByName, Is.EqualTo("Jane Doe"));
    }

    [Test]
    public void WebRow_IsCreatedByAUser_WithTheRootRowsUserId()
    {
        var root = Row(id: 90);
        root.CreatedByUserId = 17;

        var d = Map(Row(), root: root);

        Assert.That(d.Task.CreatedByKind, Is.EqualTo(AdhocActorKind.User));
        Assert.That(d.Task.CreatedByWorkerId, Is.EqualTo(0));
        Assert.That(d.Task.CreatedByEformUserId, Is.EqualTo(17));
        Assert.That(d.Events[0].ActorUserId, Is.EqualTo(17));
        Assert.That(d.Events[0].Channel, Is.EqualTo(AdhocChannel.Web));
    }

    [Test]
    public void Assignee_FromTheSiteIdColumn()
    {
        var leading = Row();
        leading.AssignedToSdkSiteId = 55;
        leading.LastAssignedToName = "Someone Else";

        var d = Map(leading);

        Assert.That(d.Assignments.Select(a => a.WorkerId), Is.EqualTo(new[] { 55 }));
        Assert.That(d.AssigneeUnresolved, Is.False);
    }

    [Test]
    public void Assignee_FromAnExactUniqueNameMatch()
    {
        var leading = Row();
        leading.LastAssignedToName = "Jane Doe";

        var d = Map(leading, new LegacyLookups(new Dictionary<string, int> { ["Jane Doe"] = 61 }, "UTC"));

        Assert.That(d.Assignments.Select(a => a.WorkerId), Is.EqualTo(new[] { 61 }));
        Assert.That(d.AssigneeUnresolved, Is.False);
    }

    [Test]
    public void Assignee_NameWithoutAMatch_IsUnresolved()
    {
        var leading = Row();
        leading.LastAssignedToName = "jane doe"; // not an exact match

        var d = Map(leading, new LegacyLookups(new Dictionary<string, int> { ["Jane Doe"] = 61 }, "UTC"));

        Assert.That(d.Assignments, Is.Empty);
        Assert.That(d.AssigneeUnresolved, Is.True);
    }

    [Test]
    public void NoAssigneeAtAll_IsNotFlagged()
    {
        var d = Map(Row());

        Assert.That(d.Assignments, Is.Empty);
        Assert.That(d.AssigneeUnresolved, Is.False);
    }

    [TestCase("Jane Doe", "Jane Doe", false)]
    [TestCase("Night shift crew", "Jane Doe", true)]
    [TestCase("", "Jane Doe", false)]
    [TestCase(null, "Jane Doe", false)]
    public void CreatedByText_BecomesACommentOnlyWhenItDiffersFromTheName(string? text, string name, bool comment)
    {
        var leading = Row();
        leading.CreatedByText = text;
        leading.CreatedByName = name;

        var comments = Map(leading).Comments;

        Assert.That(comments.Count, Is.EqualTo(comment ? 1 : 0));
        if (comment)
        {
            Assert.That(comments[0].Text, Is.EqualTo("Oprettet af (tekst): " + text));
        }
    }

    [Test]
    public void Events_CreatedAtCaseInitiated_PlusOneEditedPerOlderGeneration()
    {
        var older1 = Row(id: 1);
        older1.UpdatedAt = Initiated.AddDays(1);
        older1.LastUpdatedByName = "Older One";
        var older2 = Row(id: 2);
        older2.UpdatedAt = Initiated.AddDays(2);

        var d = Map(Row(), older: [older1, older2]);

        Assert.That(d.Events.Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Edited, AdhocEventType.Edited }));
        Assert.That(d.Events[0].OccurredAt, Is.EqualTo(Initiated));
        Assert.That(d.Events.Skip(1).All(e => e.Channel == AdhocChannel.System), Is.True);
        Assert.That(d.Events[1].ActorName, Is.EqualTo("Older One"));
    }

    [Test]
    public void Area_IsCarriedAsName_EmptyGivesNull()
    {
        var withArea = Row();
        withArea.SelectedAreaName = " Stable 2 ";
        var without = Row();
        without.SelectedAreaName = "  ";

        Assert.That(Map(withArea).AreaName, Is.EqualTo("Stable 2"));
        Assert.That(Map(without).AreaName, Is.Null);
    }

    [Test]
    public void Property_ComesFromTheNewestLeadingRow_NotTheRoot()
    {
        var root = Row(id: 90, propertyId: 1, propertyWorkerId: 10);
        var leading = Row(propertyId: 2, propertyWorkerId: 20);

        Assert.That(Map(leading, root: root).Task.PropertyId, Is.EqualTo(2));
    }

    [Test]
    public void Photos_AndDuplicateFlag_AreCarriedThrough()
    {
        var d = LegacyTaskMapper.Map(Family(Row(), photos: [5, 6], duplicate: true), NoNames);

        Assert.That(d.UploadedDataIds, Is.EqualTo(new[] { 5, 6 }));
        Assert.That(d.HadDuplicateLeading, Is.True);
        Assert.That(d.LegacyLeadingCaseId, Is.EqualTo(100));
    }

    [Test]
    public void DeadlineAndFolder_StayEmpty()
    {
        var t = Map(Row()).Task;

        Assert.That(t.Deadline, Is.Null);
        Assert.That(t.DeadlineDate, Is.Null);
        Assert.That(t.FolderId, Is.Null);
    }
}
