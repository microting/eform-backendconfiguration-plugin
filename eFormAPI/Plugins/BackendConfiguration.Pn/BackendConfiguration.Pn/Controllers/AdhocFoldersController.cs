#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Sentry;
using Services.BackendConfigurationAdhocService;
using Services.BackendConfigurationAdhocService.Access;
using Services.BackendConfigurationAdhocService.Folders;
using Services.BackendConfigurationLocalizationService;

/// <summary>
/// REST for Adhoc folders (spec §12, §17.1). Like <see cref="AdhocController"/> it resolves the web caller as an
/// <see cref="AdhocActor"/> and leaves every permission decision to the service (<see cref="AdhocPolicy"/>). A W11 move
/// refusal comes back as <c>success=false</c> with the localized text. <see cref="AdhocAccessFilter"/> answers 403 to a
/// web user without any Adhoc role when access is enforced, as on <see cref="AdhocController"/>.
/// </summary>
[Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
[TypeFilter(typeof(AdhocAccessFilter))]
[Route("api/backend-configuration-pn/adhoc")]
public class AdhocFoldersController(
    IAdhocFolderService folderService,
    IAdhocActorResolver actorResolver,
    IBackendConfigurationLocalizationService localizationService) : Controller
{
    private const string ErrorKey = "ErrorWhileUpdatingAdhocTask";

    [HttpGet]
    [Route("folders")]
    public Task<OperationDataResult<List<AdhocFolderModel>>> GetFolders() =>
        ExecuteAsync(actor => folderService.GetTree(actor), "ErrorWhileGettingAdhocTasks");

    [HttpGet]
    [Route("folders/summary")]
    public Task<OperationDataResult<AdhocFolderSummaryModel>> GetFolderSummary() =>
        ExecuteAsync(actor => folderService.GetSummary(actor), "ErrorWhileGettingAdhocTasks");

    [HttpPost]
    [Route("folders")]
    public Task<OperationDataResult<AdhocFolderModel>> CreateFolder([FromBody] AdhocFolderCreateModel model) =>
        ExecuteAsync(actor => folderService.Create(actor, model ?? new AdhocFolderCreateModel()), ErrorKey);

    [HttpPut]
    [Route("folders/{id:int}")]
    public Task<OperationDataResult<AdhocFolderModel>> RenameFolder(int id, [FromBody] AdhocFolderRenameModel model) =>
        ExecuteAsync(actor => folderService.Rename(actor, id, model ?? new AdhocFolderRenameModel()), ErrorKey);

    [HttpDelete]
    [Route("folders/{id:int}")]
    public Task<OperationDataResult<AdhocFolderDeleteResult>> DeleteFolder(int id, [FromQuery] bool dryRun = false) =>
        ExecuteAsync(actor => folderService.Delete(actor, id, dryRun), ErrorKey);

    [HttpPost]
    [Route("folders/{id:int}/move")]
    public async Task<OperationResult> MoveFolder(int id, [FromBody] AdhocFolderMoveModel model)
    {
        var result = await ExecuteAsync(async actor =>
        {
            await folderService.Move(actor, id, model ?? new AdhocFolderMoveModel());
            return true;
        }, ErrorKey);
        return new OperationResult(result.Success, result.Message);
    }

    [HttpPost]
    [Route("tasks/move")]
    public Task<OperationDataResult<AdhocTasksMoveResult>> MoveTasks([FromBody] AdhocTasksMoveModel model) =>
        ExecuteAsync(actor => folderService.MoveTasks(actor, model ?? new AdhocTasksMoveModel()), ErrorKey);

    private async Task<OperationDataResult<T>> ExecuteAsync<T>(Func<AdhocActor, Task<T>> action, string errorKey)
    {
        try
        {
            var actor = await actorResolver.ResolveWebAsync().ConfigureAwait(false);
            return new OperationDataResult<T>(true, await action(actor).ConfigureAwait(false));
        }
        catch (AdhocFolderValidationException e)
        {
            return new OperationDataResult<T>(false, localizationService.GetString(e.MessageKey, e.Args));
        }
        catch (AdhocTaskUnauthorizedException e)
        {
            return new OperationDataResult<T>(false, e.Message);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return new OperationDataResult<T>(false, $"{localizationService.GetString(errorKey)}: {e.Message}");
        }
    }
}
