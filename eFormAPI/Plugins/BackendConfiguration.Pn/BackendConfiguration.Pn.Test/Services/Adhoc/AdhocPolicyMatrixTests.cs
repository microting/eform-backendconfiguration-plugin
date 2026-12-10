#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>
/// The §6.3 permission matrix, one case per cell, on one property (10) and one task: created by site 1, explicitly
/// assigned to site 2 (who also completed it and uploaded the photo in question). Columns: Leader (a Leder site on 10,
/// web), Owner (tenant admin, web), Creator (site 1), Recipient (site 2), Other (site 3, employee on 10). Every access
/// is enforced, so the roles are exactly §6.2.
/// </summary>
[TestFixture]
public class AdhocPolicyMatrixTests
{
    private const int Property = 10;

    private static readonly AdhocTaskFacts Task = new(
        TaskId: 100, PropertyId: Property, CreatedByWorkerId: 1, CreatedByKind: AdhocActorKind.Worker,
        CreatedByEformUserId: null, ExecutionRule: 0, RecipientSiteIds: new HashSet<int> { 2 },
        CompletedByWorkerId: 2, CompletedByUserId: null, PhotoUploadedByWorkerId: 2, PhotoUploadedByUserId: null);

    private static AdhocAccess Employee(int siteId, AdhocChannel channel = AdhocChannel.App)
    {
        var actor = channel == AdhocChannel.App
            ? AdhocActor.AppWorker(siteId, $"Site {siteId}")
            : AdhocActor.WebUser(500 + siteId, $"Site {siteId}", false, false, [siteId]);
        return new AdhocAccess(actor, true, new HashSet<int> { Property }, new HashSet<int>(),
            new Dictionary<int, IReadOnlyList<int>> { [Property] = [siteId] });
    }

    private static AdhocAccess Leader(AdhocChannel channel = AdhocChannel.Web)
    {
        var actor = channel == AdhocChannel.Web
            ? AdhocActor.WebUser(7, "Jane Doe", false, false, [7])
            : AdhocActor.AppWorker(7, "Jane Doe");
        return new AdhocAccess(actor, true, new HashSet<int> { Property }, new HashSet<int> { Property },
            new Dictionary<int, IReadOnlyList<int>> { [Property] = [7] });
    }

    private static AdhocAccess Owner() =>
        new(AdhocActor.WebUser(1, "Owner", true, false), true, new HashSet<int>(), new HashSet<int>(),
            new Dictionary<int, IReadOnlyList<int>>());

    private static AdhocAccess Column(string column) => column switch
    {
        "Leader" => Leader(),
        "Owner" => Owner(),
        "Creator" => Employee(1),
        "Recipient" => Employee(2),
        "Other" => Employee(3),
        _ => throw new System.ArgumentOutOfRangeException(nameof(column)),
    };

    private static IEnumerable<TestCaseData> Cells()
    {
        // (operation, Leader, Owner, Creator, Recipient, Other); null = "—" in §6.3, omitted.
        var rows = new (AdhocOperation Op, bool? L, bool? O, bool? C, bool? R, bool? E)[]
        {
            (AdhocOperation.See, true, true, true, true, false),
            (AdhocOperation.Create, true, true, null, null, true),
            (AdhocOperation.Edit, true, true, true, false, false),
            (AdhocOperation.Dispatch, true, true, false, false, false),
            (AdhocOperation.Reassign, true, true, true, true, false),
            (AdhocOperation.Complete, true, true, true, true, false),
            (AdhocOperation.Uncomplete, true, true, true, true, false), // recipient = the completer here
            (AdhocOperation.Comment, true, true, true, true, false),
            (AdhocOperation.AddPhoto, true, true, true, true, false),
            (AdhocOperation.RemovePhoto, true, true, true, true, false), // recipient = the uploader here
            (AdhocOperation.Archive, true, true, true, false, false),
            (AdhocOperation.Restore, true, true, false, false, false),
            (AdhocOperation.Delete, true, true, true, false, false),
            (AdhocOperation.ManageFolders, true, true, false, false, false),
            (AdhocOperation.ReadRules, true, true, true, true, true),
            (AdhocOperation.WriteRules, true, true, false, false, false),
            (AdhocOperation.ManageLabels, true, true, false, false, false),
            (AdhocOperation.MarkSeen, true, null, true, true, null),
            (AdhocOperation.ReadKpis, true, true, false, false, false),
        };
        string[] columns = ["Leader", "Owner", "Creator", "Recipient", "Other"];
        foreach (var row in rows)
        {
            bool?[] cells = [row.L, row.O, row.C, row.R, row.E];
            for (var i = 0; i < columns.Length; i++)
            {
                if (cells[i] is { } expected)
                {
                    yield return new TestCaseData(row.Op, columns[i], expected)
                        .SetName($"Matrix_{row.Op}_{columns[i]}_{expected}");
                }
            }
        }
    }

    [TestCaseSource(nameof(Cells))]
    public void Matrix(AdhocOperation op, string column, bool expected)
    {
        var access = Column(column);
        var task = op is AdhocOperation.Create or AdhocOperation.ReadKpis ? null : Task;

        Assert.That(AdhocPolicy.Allows(op, access, task, Property), Is.EqualTo(expected));
    }

    [Test]
    public void Require_Refused_ThrowsUnauthorized()
    {
        Assert.Throws<AdhocTaskUnauthorizedException>(() =>
            AdhocPolicy.Require(AdhocOperation.Delete, Employee(3), Task));
        Assert.DoesNotThrow(() => AdhocPolicy.Require(AdhocOperation.Delete, Employee(1), Task));
    }

    [Test]
    public void UncompleteRecipient_OnlyTheCompleter()
    {
        var task = Task with { RecipientSiteIds = new HashSet<int> { 2, 4 } };

        Assert.That(AdhocPolicy.Allows(AdhocOperation.Uncomplete, Employee(2), task), Is.True);
        Assert.That(AdhocPolicy.Allows(AdhocOperation.Uncomplete, Employee(4), task), Is.False);
    }

    [Test]
    public void RemovePhotoRecipient_OnlyOwnUpload()
    {
        var task = Task with { RecipientSiteIds = new HashSet<int> { 2, 4 } };

        Assert.That(AdhocPolicy.Allows(AdhocOperation.RemovePhoto, Employee(2), task), Is.True);
        Assert.That(AdhocPolicy.Allows(AdhocOperation.RemovePhoto, Employee(4), task), Is.False);
    }

    [Test]
    public void AppChannelLeader_SeesLikeAnEmployee()
    {
        Assert.That(AdhocPolicy.Allows(AdhocOperation.See, Leader(AdhocChannel.App), Task), Is.False);
        Assert.That(AdhocPolicy.Allows(AdhocOperation.See, Leader(AdhocChannel.Web), Task), Is.True);
    }

    [Test]
    public void EnforcementOff_WebActorIsOwnerEverywhere()
    {
        var access = new AdhocAccess(AdhocActor.WebUser(9, "Jane Doe", false, false), false, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(access.RoleOn(99), Is.EqualTo(AdhocRole.Owner));
        Assert.That(access.LeaderScopePropertyIds, Is.Null);
        Assert.That(access.HasAnyRole, Is.True);
    }

    [Test]
    public void EnforcementOn_WebUserWithoutAnything_HasNoRole()
    {
        var access = new AdhocAccess(AdhocActor.WebUser(9, "Jane Doe", false, false), true, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(access.RoleOn(99), Is.EqualTo(AdhocRole.None));
        Assert.That(access.HasAnyRole, Is.False);
        Assert.That(access.LeaderScopePropertyIds, Is.Empty);
    }

    [Test]
    public void EnforcementOn_WebAdhocClaim_IsWebAdhocOnAllProperties()
    {
        var access = new AdhocAccess(AdhocActor.WebUser(9, "Jane Doe", false, true), true, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(access.RoleOn(99), Is.EqualTo(AdhocRole.WebAdhoc));
        Assert.That(access.HighestRole, Is.EqualTo(AdhocRole.WebAdhoc));
        Assert.That(access.LeaderScopePropertyIds, Is.Null);
        Assert.That(access.IsLeaderAnywhere, Is.True);
    }

    [Test]
    public void StampSiteFor_PicksLowestSiteLinkedToTheProperty()
    {
        var actor = AdhocActor.AppWorker(5, "Jane Doe", allSiteIds: [5, 9]);
        var access = new AdhocAccess(actor, false, new HashSet<int> { Property }, new HashSet<int>(),
            new Dictionary<int, IReadOnlyList<int>> { [Property] = [9] });

        Assert.That(access.StampSiteFor(Property), Is.EqualTo(9));
        Assert.That(access.StampSiteFor(77), Is.EqualTo(5));
        Assert.That(access.IsOwnSite(9), Is.True);
        Assert.That(access.IsOwnSite(4), Is.False);
    }

    [Test]
    public void StampSiteFor_WebUserWithoutSite_IsNull()
    {
        Assert.That(Owner().StampSiteFor(Property), Is.Null);
    }

    [Test]
    public void LegacyWebCreatedTask_HasNoCreator()
    {
        var legacy = Task with { CreatedByWorkerId = 0, CreatedByKind = AdhocActorKind.Worker };

        Assert.That(AdhocPolicy.IsCreator(Owner(), legacy), Is.False);
        Assert.That(AdhocPolicy.IsCreator(Employee(1), legacy), Is.False);
        Assert.That(AdhocPolicy.IsCreator(Employee(3), legacy), Is.False);
    }

    [Test]
    public void WebCreatedTask_CreatorIsTheUser()
    {
        var web = Task with { CreatedByWorkerId = 0, CreatedByKind = AdhocActorKind.User, CreatedByEformUserId = 1 };

        Assert.That(AdhocPolicy.IsCreator(Owner(), web), Is.True);
        Assert.That(AdhocPolicy.IsCreator(Employee(1), web), Is.False);
    }

    [Test]
    public void ExecutionRuleEveryone_AnyEmployeeOnThePropertyIsRecipient()
    {
        var everyone = Task with { ExecutionRule = 1 };

        Assert.That(AdhocPolicy.IsRecipient(Employee(3), everyone), Is.True);
        Assert.That(AdhocPolicy.Allows(AdhocOperation.See, Employee(3), everyone), Is.True);
    }

    [Test]
    public void AppWorker_LostPropertyAccess_CannotSeeOwnTask()
    {
        var actor = AdhocActor.AppWorker(1, "Jane Doe");
        var access = new AdhocAccess(actor, false, new HashSet<int>(), new HashSet<int>(),
            new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(AdhocPolicy.Allows(AdhocOperation.See, access, Task), Is.False);
    }

    [Test]
    public void Actor_Factories()
    {
        var app = AdhocActor.AppWorker(5, "Jane Doe", "2.0.0+1", [9, 5]);
        Assert.That(app.Kind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(app.SiteIds, Is.EqualTo(new[] { 5, 9 }));
        Assert.That(app.PrimarySiteId, Is.EqualTo(5));
        Assert.That(app.Channel, Is.EqualTo(AdhocChannel.App));
        Assert.That(app.IsNewClient, Is.True);

        var web = AdhocActor.WebUser(3, "Jane Doe", false, true);
        Assert.That(web.Kind, Is.EqualTo(AdhocActorKind.User));
        Assert.That(web.PrimarySiteId, Is.Null);
        Assert.That(web.Channel, Is.EqualTo(AdhocChannel.Web));
        Assert.That(web.IsNewClient, Is.False);

        var webWithSite = AdhocActor.WebUser(3, "Jane Doe", false, false, [8, 4]);
        Assert.That(webWithSite.Kind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(webWithSite.PrimarySiteId, Is.EqualTo(4));

        var system = AdhocActor.System("Kontrol");
        Assert.That(system.Kind, Is.EqualTo(AdhocActorKind.System));
        Assert.That(system.Channel, Is.EqualTo(AdhocChannel.System));
        Assert.That(system.UserId, Is.Null);
    }

    [TestCase(AdhocOperation.Complete)]
    [TestCase(AdhocOperation.Comment)]
    [TestCase(AdhocOperation.AddPhoto)]
    [TestCase(AdhocOperation.Reassign)]
    public void AppRecipient_TakenOffTheProperty_LosesTaskWork_WebRecipientKeepsIt(AdhocOperation op)
    {
        var offProperty = new AdhocAccess(AdhocActor.AppWorker(2, "Jane Doe"), true, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());
        var webRecipient = new AdhocAccess(AdhocActor.WebUser(9, "Jane Doe", false, false, [2]), true,
            new HashSet<int>(), new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(AdhocPolicy.Allows(op, offProperty, Task), Is.False);
        Assert.That(AdhocPolicy.Allows(op, webRecipient, Task), Is.True);
    }

    [TestCase(AdhocOperation.Edit)]
    [TestCase(AdhocOperation.Archive)]
    [TestCase(AdhocOperation.Delete)]
    public void AppCreator_TakenOffTheProperty_LosesCreatorRights_WebCreatorKeepsThem(AdhocOperation op)
    {
        var offProperty = new AdhocAccess(AdhocActor.AppWorker(1, "Jane Doe"), true, new HashSet<int>(),
            new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());
        var webCreator = new AdhocAccess(AdhocActor.WebUser(9, "Jane Doe", false, false, [1]), true,
            new HashSet<int>(), new HashSet<int>(), new Dictionary<int, IReadOnlyList<int>>());

        Assert.That(AdhocPolicy.Allows(op, offProperty, Task), Is.False);
        Assert.That(AdhocPolicy.Allows(op, webCreator, Task), Is.True);
        Assert.That(AdhocPolicy.Allows(op, Employee(1), Task), Is.True, "still allowed while on the property");
    }
}
