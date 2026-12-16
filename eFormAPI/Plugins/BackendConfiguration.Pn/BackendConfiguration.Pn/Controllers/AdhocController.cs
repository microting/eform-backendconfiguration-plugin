/*
The MIT License (MIT)
Copyright (c) 2007 - 2026 Microting A/S
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using Sentry;

namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Services.BackendConfigurationAdhocService;
using Services.BackendConfigurationAdhocService.Access;
using Services.BackendConfigurationAdhocService.Kpis;
using Services.BackendConfigurationAdhocService.Rules;
using Services.BackendConfigurationLocalizationService;

/// <summary>
/// REST façade for ad-hoc tasks, consumed by the eFormAPI dashboard. Shares
/// <see cref="IBackendConfigurationAdhocService"/> with <c>AdhocGrpcService</c> (app): every route resolves the web
/// caller as an <see cref="AdhocActor"/> (<see cref="IAdhocActorResolver.ResolveWebAsync"/>) and forwards it; what the
/// actor may do is decided in the service by <see cref="AdhocPolicy"/> (spec §6.3), never here.
///
/// Reach is bounded server-side: the class-level plugin-access policy keeps users without backend-configuration access
/// out entirely; with <c>AdhocAccessEnforced</c> on, <see cref="AdhocAccessFilter"/> answers 403 to a web user without
/// any Adhoc role, and the service's policy scopes the rest. With it off (the default, §7.4) every web actor is Owner everywhere - the behaviour before M6 - but writes
/// now carry the real actor instead of the synthetic worker id 0. Do NOT rely on the Angular route guard: it only hides
/// the page.
/// </summary>
[Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
[TypeFilter(typeof(AdhocAccessFilter))]
[Route("api/backend-configuration-pn/adhoc")]
public class AdhocController : Controller
{
    private readonly IBackendConfigurationAdhocService _adhocService;
    private readonly IAdhocActorResolver _actorResolver;
    private readonly IBackendConfigurationLocalizationService _localizationService;
    private readonly IAdhocAdminService _adminService;
    private readonly IAdhocKpiService _kpiService;

    public AdhocController(
        IBackendConfigurationAdhocService adhocService,
        IAdhocActorResolver actorResolver,
        IBackendConfigurationLocalizationService localizationService,
        IAdhocAdminService adminService,
        IAdhocKpiService kpiService)
    {
        _adhocService = adhocService;
        _actorResolver = actorResolver;
        _localizationService = localizationService;
        _adminService = adminService;
        _kpiService = kpiService;
    }

    /// <summary>Who the caller is to Adhoc: kind, name, role and reachable properties (spec §17.1).</summary>
    [HttpGet]
    [Route("me")]
    public async Task<OperationDataResult<AdhocMeModel>> GetMe()
    {
        return await ExecuteAsync(actor => _adhocService.GetMe(actor), "ErrorWhileGettingAdhocTasks");
    }

    /// <summary>
    /// The key figures D1-D4 (spec §16) for the caller's leader scope or one property in it; <c>from</c>/<c>to</c> are
    /// tenant-local yyyy-MM-dd, inclusive. 403 for a caller who is no leader or asks for a property outside their scope
    /// (the web shows a neutral state); 400 when from is after to.
    /// </summary>
    [HttpGet]
    [Route("kpis")]
    public async Task<IActionResult> GetKpis([FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] int? propertyId)
    {
        try
        {
            var actor = await _actorResolver.ResolveWebAsync().ConfigureAwait(false);
            var kpis = await _kpiService.GetKpis(actor, from, to, propertyId).ConfigureAwait(false);
            return Ok(new OperationDataResult<AdhocKpisModel>(true, kpis));
        }
        catch (AdhocTaskUnauthorizedException)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (ArgumentException e)
        {
            return BadRequest(new OperationResult(false, e.Message));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return Ok(new OperationDataResult<AdhocKpisModel>(false,
                $"{_localizationService.GetString("ErrorWhileGettingAdhocTasks")}: {e.Message}"));
        }
    }

    // -----------------------------------------------------------------
    // Tasks
    // -----------------------------------------------------------------

    [HttpPost]
    [Route("index")]
    public async Task<OperationDataResult<AdhocTaskIndexResultModel>> Index([FromBody] AdhocTaskFiltersModel filters)
    {
        return await ExecuteAsync(
            actor => _adhocService.IndexTasks(actor, filters ?? new AdhocTaskFiltersModel()),
            "ErrorWhileGettingAdhocTasks");
    }

    [HttpPost]
    [Route("history/index")]
    public async Task<OperationDataResult<Paged<AdhocTaskHistoryRowModel>>> HistoryIndex([FromBody] AdhocHistoryFiltersModel filters)
    {
        return await ExecuteAsync(
            actor => _adhocService.ListHistory(actor, filters ?? new AdhocHistoryFiltersModel()),
            "ErrorWhileGettingAdhocHistory");
    }

    [HttpPost]
    [Route("{id:int}/copy")]
    public async Task<OperationDataResult<AdhocTaskModel>> CopyTask(int id, [FromBody] AdhocCopyTaskModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.CopyTask(actor, id, model?.IncludeComments ?? false),
            "ErrorWhileCopyingAdhocTask");
    }

    [HttpGet]
    [Route("{id:int}")]
    public async Task<OperationDataResult<AdhocTaskModel>> GetTask(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.GetTask(actor, id),
            "ErrorWhileGettingAdhocTask");
    }

    [HttpPost]
    public async Task<OperationDataResult<AdhocTaskModel>> CreateTask([FromBody] AdhocTaskCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.CreateTask(actor, model),
            "ErrorWhileCreatingAdhocTask");
    }

    [HttpPut]
    [Route("{id:int}")]
    public async Task<OperationDataResult<AdhocTaskModel>> UpdateTask(int id, [FromBody] AdhocTaskCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.UpdateTask(actor, id, model),
            "ErrorWhileUpdatingAdhocTask");
    }

    /// <summary>Udsend (spec §13.1): the task and the toast; a precondition answers success=false with its reason.</summary>
    [HttpPost]
    [Route("{id:int}/dispatch")]
    public async Task<OperationDataResult<AdhocDispatchResultModel>> Dispatch(int id, [FromBody] AdhocDispatchModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.Dispatch(actor, id, model ?? new AdhocDispatchModel()),
            "ErrorWhileDispatchingAdhocTask");
    }

    /// <summary>Reassign / Overdrag (spec §13.2): the full new set of sites and groups.</summary>
    [HttpPost]
    [Route("{id:int}/reassign")]
    public async Task<OperationDataResult<AdhocTaskModel>> Reassign(int id, [FromBody] AdhocReassignModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.Reassign(actor, id, model ?? new AdhocReassignModel()),
            "ErrorWhileUpdatingAdhocTask");
    }

    [HttpPost]
    [Route("{id:int}/completed")]
    public async Task<OperationDataResult<AdhocTaskModel>> SetCompleted(int id, [FromBody] AdhocSetCompletedModel model)
    {
        var completed = model?.Completed ?? true;
        return await ExecuteAsync(
            actor => _adhocService.SetCompleted(actor, id, completed, model?.CompletedByWorkerId),
            "ErrorWhileUpdatingAdhocTask");
    }

    [HttpPost]
    [Route("{id:int}/archive")]
    public async Task<OperationDataResult<AdhocTaskModel>> Archive(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.Archive(actor, id),
            "ErrorWhileUpdatingAdhocTask");
    }

    [HttpPost]
    [Route("{id:int}/restore")]
    public async Task<OperationDataResult<AdhocTaskModel>> Restore(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.Restore(actor, id),
            "ErrorWhileUpdatingAdhocTask");
    }

    [HttpPost]
    [Route("{id:int}/reopen")]
    public async Task<OperationDataResult<AdhocTaskModel>> Reopen(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.Reopen(actor, id),
            "ErrorWhileUpdatingAdhocTask");
    }

    [HttpDelete]
    [Route("{id:int}")]
    public async Task<OperationResult> DeleteTask(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.Delete(actor, id),
            "ErrorWhileDeletingAdhocTask");
    }

    [HttpPost]
    [Route("{id:int}/comments")]
    public async Task<OperationDataResult<AdhocTaskModel>> AddComment(int id, [FromBody] AdhocCommentCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.AddComment(actor, id, model?.Text ?? string.Empty, string.IsNullOrEmpty(model?.ClientRequestId) ? null : model.ClientRequestId),
            "ErrorWhileUpdatingAdhocTask");
    }

    // -----------------------------------------------------------------
    // Reference data
    // -----------------------------------------------------------------

    [HttpGet]
    [Route("properties")]
    public async Task<OperationDataResult<List<AdhocPropertyModel>>> ListProperties()
    {
        return await ExecuteAsync(
            actor => _adhocService.ListProperties(actor),
            "ErrorWhileGettingAdhocProperties");
    }

    [HttpGet]
    [Route("areas")]
    public async Task<OperationDataResult<List<AdhocAreaModel>>> ListAreas(int propertyId)
    {
        return await ExecuteAsync(
            actor => _adhocService.ListAreas(actor, propertyId),
            "ErrorWhileGettingAdhocAreas");
    }

    [HttpPost]
    [Route("areas")]
    public async Task<OperationDataResult<List<AdhocAreaModel>>> CreateAreas([FromBody] AdhocAreaCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.CreateAreas(actor, model?.PropertyId ?? 0, model?.Names ?? []),
            "ErrorWhileCreatingAdhocAreas");
    }

    [HttpPut]
    [Route("areas/{id:int}")]
    public async Task<OperationDataResult<AdhocAreaModel>> RenameArea(int id, [FromBody] AdhocAreaRenameModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.RenameArea(actor, id, model?.Name ?? string.Empty),
            "ErrorWhileUpdatingAdhocArea");
    }

    [HttpDelete]
    [Route("areas/{id:int}")]
    public async Task<OperationResult> DeleteArea(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.DeleteArea(actor, id),
            "ErrorWhileDeletingAdhocArea");
    }

    [HttpGet]
    [Route("workers")]
    public async Task<OperationDataResult<List<AdhocWorkerModel>>> ListWorkers(int? propertyId)
    {
        return await ExecuteAsync(
            actor => _adhocService.ListWorkers(actor, propertyId),
            "ErrorWhileGettingAdhocWorkers");
    }

    /// <summary>Worker groups with live members on the property (spec §17.1), for Udsend and the Regler tab.</summary>
    [HttpGet]
    [Route("groups")]
    public async Task<OperationDataResult<List<AdhocGroupModel>>> ListGroups(int propertyId)
    {
        return await ExecuteAsync(
            actor => _adhocService.ListGroups(actor, propertyId),
            "ErrorWhileGettingAdhocGroups");
    }

    // -----------------------------------------------------------------
    // Rules (Regler, spec §9) - the rule service is taken per action, so the constructor stays as it was.
    // -----------------------------------------------------------------

    [HttpGet]
    [Route("rules")]
    public async Task<OperationDataResult<AdhocRuleModel>> GetRules([FromServices] IAdhocRuleService rules)
    {
        return await ExecuteAsync(actor => rules.GetSubmitOnlyAsync(actor), "ErrorWhileGettingAdhocRules");
    }

    [HttpPut]
    [Route("rules/submit_only")]
    public async Task<OperationDataResult<AdhocRuleModel>> UpdateSubmitOnlyRule(
        [FromServices] IAdhocRuleService rules, [FromBody] AdhocRuleUpdateModel model)
    {
        return await ExecuteAsync(actor => rules.UpdateSubmitOnlyAsync(actor, model ?? new AdhocRuleUpdateModel()),
            "ErrorWhileUpdatingAdhocRules");
    }

    // -----------------------------------------------------------------
    // Tags
    // -----------------------------------------------------------------

    [HttpGet]
    [Route("tags")]
    public async Task<OperationDataResult<List<AdhocTagModel>>> ListTags()
    {
        return await ExecuteAsync(
            actor => _adhocService.ListTags(actor),
            "ErrorWhileGettingAdhocTags");
    }

    [HttpPost]
    [Route("tags")]
    public async Task<OperationDataResult<AdhocTagModel>> CreateTag([FromBody] AdhocTagCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.CreateTag(actor, model?.Name ?? string.Empty),
            "ErrorWhileCreatingAdhocTag");
    }

    [HttpPut]
    [Route("tags/{id:int}")]
    public async Task<OperationDataResult<AdhocTagModel>> RenameTag(int id, [FromBody] AdhocTagCreateModel model)
    {
        return await ExecuteAsync(
            actor => _adhocService.RenameTag(actor, id, model?.Name ?? string.Empty),
            "ErrorWhileUpdatingAdhocTag");
    }

    [HttpDelete]
    [Route("tags/{id:int}")]
    public async Task<OperationResult> DeleteTag(int id)
    {
        return await ExecuteAsync(
            actor => _adhocService.DeleteTag(actor, id),
            "ErrorWhileDeletingAdhocTag");
    }

    // -----------------------------------------------------------------
    // Photos
    // -----------------------------------------------------------------

    [HttpPost]
    [Route("{id:int}/photos")]
    public async Task<OperationDataResult<AdhocTaskPhotoModel>> UploadPhoto(int id, IFormFile file)
    {
        return await ExecuteAsync(async actor =>
        {
            if (file == null || file.Length == 0)
            {
                throw new ArgumentException("A non-empty file must be uploaded.", nameof(file));
            }

            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream).ConfigureAwait(false);

            var contentType = file.ContentType ?? string.Empty;
            var photoId = await _adhocService
                .SavePhoto(actor, id, stream.ToArray(), contentType)
                .ConfigureAwait(false);

            return new AdhocTaskPhotoModel { Id = photoId, ContentType = contentType };
        }, "ErrorWhileUploadingAdhocPhoto");
    }

    /// <summary>Explicit photo removal (spec §10.3); removing an already removed photo answers with the task.</summary>
    [HttpDelete]
    [Route("{id:int}/photos/{photoId:int}")]
    public async Task<OperationDataResult<AdhocTaskModel>> RemovePhoto(int id, int photoId)
    {
        return await ExecuteAsync(actor => _adhocService.RemovePhoto(actor, id, photoId),
            "ErrorWhileRemovingAdhocPhoto");
    }

    [HttpGet]
    [Route("photos/{photoId:int}")]
    public async Task<IActionResult> GetPhoto(int photoId)
    {
        try
        {
            var actor = await _actorResolver.ResolveWebAsync().ConfigureAwait(false);
            var (content, contentType) = await _adhocService
                .GetPhoto(actor, photoId)
                .ConfigureAwait(false);
            return File(content, string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
        }
        catch (AdhocTaskPhotoNotFoundException)
        {
            return NotFound();
        }
        catch (AdhocTaskUnauthorizedException)
        {
            return Forbid();
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return StatusCode(500, $"{_localizationService.GetString("ErrorWhileGettingAdhocPhoto")}: {e.Message}");
        }
    }

    // -----------------------------------------------------------------
    // Owner-only one-off data fixes, run per tenant by the fleet scripts (spec §7.3; WS-C D5). dryRun defaults to true.
    // -----------------------------------------------------------------

    [HttpPost]
    [Route("admin/backfill-deadlines")]
    public Task<IActionResult> BackfillDeadlines([FromQuery] bool dryRun = true) =>
        OwnerOnlyAsync(() => _adminService.BackfillDeadlinesAsync(dryRun), "ErrorWhileUpdatingAdhocTask");

    [HttpPost]
    [Route("admin/resync-status")]
    public Task<IActionResult> ResyncStatus([FromQuery] bool dryRun = true) =>
        OwnerOnlyAsync(() => _adminService.ResyncStatusAsync(dryRun), "ErrorWhileUpdatingAdhocTask");

    /// <summary>Phase 5: asks the background worker for a legacy migration pass; only writes the request row.</summary>
    [HttpPost]
    [Route("admin/legacy-migration")]
    public Task<IActionResult> RequestLegacyMigration([FromBody] AdhocLegacyMigrationRequestModel? model) =>
        OwnerOnlyAsync(async () =>
        {
            await _adminService.RequestLegacyMigrationAsync(model?.DryRun ?? true).ConfigureAwait(false);
            return true;
        }, "ErrorWhileUpdatingAdhocTask");

    [HttpGet]
    [Route("admin/legacy-migration")]
    public Task<IActionResult> LegacyMigrationStatus() =>
        OwnerOnlyAsync(() => _adminService.LegacyMigrationStatusAsync(), "ErrorWhileGettingAdhocTasks");

    /// <summary>
    /// Phase 6: a follow-up task from an inspection (the M6 control module). Idempotent on the SourceRef; 400 for
    /// invalid input, 404 when the follow-up was made and deleted since.
    /// </summary>
    [HttpPost]
    [Route("admin/follow-ups")]
    public async Task<IActionResult> CreateFollowUp([FromBody] AdhocFollowUpCreateModel model)
    {
        try
        {
            return await OwnerOnlyAsync(() => _adhocService.CreateFollowUp(model), "ErrorWhileCreatingAdhocTask",
                rethrow: e => e is ArgumentException or AdhocTaskNotFoundException).ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            return BadRequest(new OperationResult(false, e.Message));
        }
        catch (AdhocTaskNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// HTTP 403 unless the caller is a tenant admin; otherwise the action's result as an OperationDataResult.
    /// Exceptions matching <paramref name="rethrow"/> go to the caller instead.
    /// </summary>
    private async Task<IActionResult> OwnerOnlyAsync<T>(Func<Task<T>> action, string errorKey,
        Func<Exception, bool>? rethrow = null)
    {
        var actor = await _actorResolver.ResolveWebAsync().ConfigureAwait(false);
        if (!actor.IsTenantAdmin)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            return Ok(new OperationDataResult<T>(true, await action().ConfigureAwait(false)));
        }
        catch (Exception e) when (rethrow?.Invoke(e) != true)
        {
            SentrySdk.CaptureException(e);
            return Ok(new OperationDataResult<T>(false, $"{_localizationService.GetString(errorKey)}: {e.Message}"));
        }
    }

    // -----------------------------------------------------------------
    // try/catch -> OperationDataResult/OperationResult, mirroring
    // TaskManagementController's convention.
    // -----------------------------------------------------------------

    private async Task<OperationDataResult<T>> ExecuteAsync<T>(Func<AdhocActor, Task<T>> action, string errorKey)
    {
        try
        {
            var actor = await _actorResolver.ResolveWebAsync().ConfigureAwait(false);
            var result = await action(actor).ConfigureAwait(false);
            return new OperationDataResult<T>(true, result);
        }
        catch (AdhocPreconditionException e)
        {
            return new OperationDataResult<T>(false, e.Reason);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return new OperationDataResult<T>(false, $"{_localizationService.GetString(errorKey)}: {e.Message}");
        }
    }

    private async Task<OperationResult> ExecuteAsync(Func<AdhocActor, Task> action, string errorKey)
    {
        try
        {
            var actor = await _actorResolver.ResolveWebAsync().ConfigureAwait(false);
            await action(actor).ConfigureAwait(false);
            return new OperationResult(true);
        }
        catch (AdhocPreconditionException e)
        {
            return new OperationResult(false, e.Reason);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return new OperationResult(false, $"{_localizationService.GetString(errorKey)}: {e.Message}");
        }
    }
}
