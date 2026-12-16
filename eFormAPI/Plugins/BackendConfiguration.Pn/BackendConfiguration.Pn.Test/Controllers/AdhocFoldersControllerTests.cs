#nullable enable
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Wiring of <see cref="AdhocFoldersController"/>: routes, the plugin policy, the resolved web actor forwarded to the
/// service, and how a W11 refusal and a permission refusal come back (<c>success=false</c>).
/// </summary>
[TestFixture]
public class AdhocFoldersControllerTests
{
    private const string TooDeepDa =
        "Der kan højst være tre niveauer af mapper. \"{0}\" har selv undermapper og kan ikke ligge så dybt.";

    private static readonly AdhocActor Actor = AdhocActor.WebUser(7, "Jane Doe", false, true);

    private static (AdhocFoldersController Sut, IAdhocFolderService Service) CreateSut()
    {
        var service = Substitute.For<IAdhocFolderService>();
        var actors = Substitute.For<IAdhocActorResolver>();
        actors.ResolveWebAsync().Returns(Actor);
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(AdhocFolderValidationException.TooDeep, Arg.Any<object[]>())
            .Returns(ci => string.Format(TooDeepDa, ci.ArgAt<object[]>(1)));
        return (new AdhocFoldersController(service, actors, localization), service);
    }

    [Test]
    public void Controller_RoutesAndFilters()
    {
        var type = typeof(AdhocFoldersController);
        Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()?.Policy,
            Is.EqualTo(BackendConfigurationClaims.AccessBackendConfigurationPlugin));
        Assert.That(type.GetCustomAttribute<RouteAttribute>()?.Template, Is.EqualTo("api/backend-configuration-pn/adhoc"));
        Assert.That(type.GetCustomAttribute<TypeFilterAttribute>()?.ImplementationType,
            Is.EqualTo(typeof(AdhocAccessFilter)));

        string Route(string method) => type.GetMethod(method)!.GetCustomAttribute<RouteAttribute>()!.Template;
        string Verb(string method) => type.GetMethod(method)!.GetCustomAttributes()
            .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Single().HttpMethods.Single();

        Assert.That((Verb("GetFolders"), Route("GetFolders")), Is.EqualTo(("GET", "folders")));
        Assert.That((Verb("GetFolderSummary"), Route("GetFolderSummary")), Is.EqualTo(("GET", "folders/summary")));
        Assert.That((Verb("CreateFolder"), Route("CreateFolder")), Is.EqualTo(("POST", "folders")));
        Assert.That((Verb("RenameFolder"), Route("RenameFolder")), Is.EqualTo(("PUT", "folders/{id:int}")));
        Assert.That((Verb("DeleteFolder"), Route("DeleteFolder")), Is.EqualTo(("DELETE", "folders/{id:int}")));
        Assert.That((Verb("MoveFolder"), Route("MoveFolder")), Is.EqualTo(("POST", "folders/{id:int}/move")));
        Assert.That((Verb("MoveTasks"), Route("MoveTasks")), Is.EqualTo(("POST", "tasks/move")));
        Assert.That(type.GetMethod("DeleteFolder")!.GetParameters()[1].GetCustomAttribute<FromQueryAttribute>(),
            Is.Not.Null);
    }

    [Test]
    public async Task ValidationException_BecomesFailureWithTheDanishText()
    {
        var (sut, service) = CreateSut();
        service.Move(Actor, 3, Arg.Any<AdhocFolderMoveModel>())
            .ThrowsAsync(new AdhocFolderValidationException(AdhocFolderValidationException.TooDeep, "Stalde"));

        var result = await sut.MoveFolder(3, new AdhocFolderMoveModel { ParentId = 1 });

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(
            "Der kan højst være tre niveauer af mapper. \"Stalde\" har selv undermapper og kan ikke ligge så dybt."));
    }

    [Test]
    public async Task Unauthorized_BecomesFailure()
    {
        var (sut, service) = CreateSut();
        service.Create(Actor, Arg.Any<AdhocFolderCreateModel>())
            .ThrowsAsync(new AdhocTaskUnauthorizedException("no"));

        var result = await sut.CreateFolder(new AdhocFolderCreateModel { Name = "Drift" });

        Assert.That(result.Success, Is.False);
    }

    [Test]
    public async Task EveryRoute_ForwardsTheResolvedWebActor()
    {
        var (sut, service) = CreateSut();

        await sut.GetFolders();
        await sut.GetFolderSummary();
        await sut.CreateFolder(new AdhocFolderCreateModel { Name = "Drift", ParentId = 2 });
        await sut.RenameFolder(4, new AdhocFolderRenameModel { Name = "Drift" });
        await sut.DeleteFolder(4, true);
        await sut.MoveFolder(4, new AdhocFolderMoveModel());
        await sut.MoveTasks(new AdhocTasksMoveModel { TaskIds = [1, 2], FolderId = 4 });

        await service.Received(1).GetTree(Actor);
        await service.Received(1).GetSummary(Actor);
        await service.Received(1).Create(Actor, Arg.Is<AdhocFolderCreateModel>(m => m.Name == "Drift" && m.ParentId == 2));
        await service.Received(1).Rename(Actor, 4, Arg.Is<AdhocFolderRenameModel>(m => m.Name == "Drift"));
        await service.Received(1).Delete(Actor, 4, true);
        await service.Received(1).Move(Actor, 4, Arg.Any<AdhocFolderMoveModel>());
        await service.Received(1).MoveTasks(Actor, Arg.Is<AdhocTasksMoveModel>(m => m.FolderId == 4));
    }
}
