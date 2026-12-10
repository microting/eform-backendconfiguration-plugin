#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The comment push (§15, phase 4): to the task's effective recipients and its worker creator, never the author; once
/// per comment, never on a replay, and at most one unsent comment push per task and person.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocNotificationCommentTests : TestBaseSetup
{
    private const int Team = 7201;

    private int _property;
    private int _creator;
    private int _recipient;
    private int _other;
    private int _member;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        await AdhocTestKit.SetDispatchPushAsync(db, true);
        (_creator, _recipient, _other, _member) =
            (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _other, _member);
    }

    private Dictionary<int, int[]> _groups = new();

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!,
        tags: AdhocTestKit.Groups(_property, _groups));

    /// <summary>A task created by the worker <see cref="_creator"/> for <paramref name="assigned"/>; its Assigned rows cleared.</summary>
    private async Task<int> TaskAsync(List<int>? assigned = null, List<int>? groups = null)
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), new AdhocTaskCreateModel
        {
            Title = "Skift filter",
            PropertyId = _property,
            AssignedWorkerIds = assigned ?? [_recipient, _other],
            GroupIds = groups ?? [],
        });
        await BackendConfigurationPnDbContext!.AdhocNotifications.ExecuteDeleteAsync();
        return task.Id;
    }

    private async Task<List<AdhocNotification>> CommentRowsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == taskId && n.Type == AdhocNotificationType.Comment)
            .OrderBy(n => n.Id).ToListAsync();

    private async Task<List<int?>> SitesAsync(int taskId) =>
        (await CommentRowsAsync(taskId)).Select(r => r.RecipientSiteId).Order().ToList();

    [Test]
    public async Task Comment_ByRecipient_NotifiesCreatorAndOtherRecipients_NotTheAuthor()
    {
        var taskId = await TaskAsync();

        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Tjek pumpen");

        var rows = await CommentRowsAsync(taskId);
        Assert.That(rows.Select(r => r.RecipientSiteId), Is.EquivalentTo(new int?[] { _creator, _other }));
        var comment = await BackendConfigurationPnDbContext!.AdhocTaskComments.AsNoTracking()
            .SingleAsync(c => c.AdhocTaskId == taskId);
        Assert.That(rows.Select(r => r.DedupeKey),
            Is.EquivalentTo(new[] { $"5:{taskId}:s{_creator}:{comment.Id}", $"5:{taskId}:s{_other}:{comment.Id}" }));
        using var payload = JsonDocument.Parse(rows[0].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("title").GetString(),
            Is.EqualTo($"Worker {_recipient} kommenterede Skift filter"));
        Assert.That(payload.RootElement.GetProperty("body").GetString(), Is.EqualTo("Adhoc"), "no comment text");
    }

    [Test]
    public async Task Comment_ByWebUser_NotifiesWorkerRecipients()
    {
        var taskId = await TaskAsync();

        await Sut().AddComment(AdhocTestKit.Owner(), taskId, "Husk nøglen");

        Assert.That(await SitesAsync(taskId), Is.EquivalentTo(new int?[] { _creator, _recipient, _other }));
    }

    [Test]
    public async Task CommentReplay_QueuesNoSecondPush()
    {
        var taskId = await TaskAsync();
        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Tjek pumpen", "req-1");
        await BackendConfigurationPnDbContext!.AdhocNotifications
            .ExecuteUpdateAsync(x => x.SetProperty(n => n.Status, AdhocNotificationStatus.Sent));

        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Tjek pumpen", "req-1");

        Assert.That(await CommentRowsAsync(taskId), Has.Count.EqualTo(2), "only the first call's two rows");
    }

    [Test]
    public async Task SecondComment_WhileFirstPending_IsCoalesced()
    {
        var taskId = await TaskAsync();
        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Første");

        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Anden");

        Assert.That(await SitesAsync(taskId), Is.EquivalentTo(new int?[] { _creator, _other }));
    }

    [Test]
    public async Task SecondComment_AfterFirstSent_QueuesAgain()
    {
        var taskId = await TaskAsync();
        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Første");
        await BackendConfigurationPnDbContext!.AdhocNotifications
            .ExecuteUpdateAsync(x => x.SetProperty(n => n.Status, AdhocNotificationStatus.Sent));

        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Anden");

        Assert.That(await SitesAsync(taskId), Is.EquivalentTo(new int?[] { _creator, _creator, _other, _other }));
    }

    [Test]
    public async Task Comment_GroupRecipient_FollowsLiveMembership()
    {
        _groups = new Dictionary<int, int[]> { [Team] = [_member] };
        var taskId = await TaskAsync([], [Team]);
        // _member left the group, _other joined.
        _groups = new Dictionary<int, int[]> { [Team] = [_other] };

        await Sut().AddComment(AdhocTestKit.Worker(_creator), taskId, "Status?");

        Assert.That(await SitesAsync(taskId), Is.EquivalentTo(new int?[] { _other }));
    }

    [Test]
    public async Task Comment_PushDisabled_QueuesNothing()
    {
        var taskId = await TaskAsync();
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, false);

        await Sut().AddComment(AdhocTestKit.Worker(_recipient), taskId, "Tjek pumpen");

        Assert.That(await CommentRowsAsync(taskId), Is.Empty);
    }

    [Test]
    public async Task Comment_ViaGrpcAddComment_QueuesTheSame()
    {
        var taskId = await TaskAsync();
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _recipient,
            tags: AdhocTestKit.Groups(_property, _groups));

        await grpc.AddComment(new AddCommentRequest { TaskId = taskId.ToString(), Text = "Tjek pumpen" },
            new AdhocCallContext());

        Assert.That(await SitesAsync(taskId), Is.EquivalentTo(new int?[] { _creator, _other }));
    }
}
