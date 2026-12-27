#nullable enable
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <inheritdoc />
/// <remarks>
/// The draft is the editor model as JSON, one row per template (unique in any state, so a removed draft is revived).
/// It is not validated when saved: "Udgiv" runs part 2's whole save path, which refuses an invalid model with 400 and
/// keeps the draft.
/// </remarks>
public sealed class ComplianceTemplateDraftService(
    BackendConfigurationPnDbContext dbContext,
    ComplianceTemplateService templateService) : IComplianceTemplateDraftService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<OperationResult> SaveDraftAsync(int templateId, ComplianceTemplateModel model,
        CancellationToken ct = default)
    {
        await UnlockedTemplateAsync(templateId, ct).ConfigureAwait(false);
        model.Id = templateId;
        model.TypeLocked = null; // read only: worked out on every read, never stored
        var json = JsonSerializer.Serialize(model);
        var draft = await dbContext.ControlTemplateDrafts
            .FirstOrDefaultAsync(x => x.ControlTemplateId == templateId, ct).ConfigureAwait(false);
        if (draft == null)
        {
            await new ControlTemplateDraft { ControlTemplateId = templateId, ModelJson = json }.Create(dbContext)
                .ConfigureAwait(false);
        }
        else
        {
            draft.ModelJson = json;
            draft.WorkflowState = Constants.WorkflowStates.Created;
            await draft.Update(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    public async Task<OperationDataResult<ComplianceTemplateModel?>> GetDraftAsync(int templateId,
        CancellationToken ct = default)
    {
        await LiveTemplateAsync(templateId, ct).ConfigureAwait(false);
        var draft = await LiveDraftAsync(templateId, ct).ConfigureAwait(false);
        return new OperationDataResult<ComplianceTemplateModel?>(true, draft == null ? null : Read(draft, templateId));
    }

    public async Task<OperationResult> PublishAsync(int templateId, CancellationToken ct = default)
    {
        await UnlockedTemplateAsync(templateId, ct).ConfigureAwait(false);
        var draft = await LiveDraftAsync(templateId, ct).ConfigureAwait(false)
                    ?? throw ComplianceRequestException.NotFound(ComplianceControlSetErrors.DraftNotFound);

        // A refused save throws before this point; a failed result keeps the draft too, so nothing is lost.
        var result = await templateService.SaveFormAsync(templateId, Read(draft, templateId), ct).ConfigureAwait(false);
        if (result.Success)
        {
            await draft.Delete(dbContext).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<OperationDataResult<ComplianceTemplateDraftStateModel>> GetDraftStateAsync(int templateId,
        CancellationToken ct = default)
    {
        var draft = await GetDraftAsync(templateId, ct).ConfigureAwait(false);
        var inUse = await ControlTemplateUsage.HasLiveLinkAsync(dbContext, templateId, ct).ConfigureAwait(false);
        return new OperationDataResult<ComplianceTemplateDraftStateModel>(true,
            new ComplianceTemplateDraftStateModel { InUse = inUse, Draft = draft.Model });
    }

    public async Task<OperationResult> DeleteDraftAsync(int templateId, CancellationToken ct = default)
    {
        await UnlockedTemplateAsync(templateId, ct).ConfigureAwait(false);
        var draft = await LiveDraftAsync(templateId, ct).ConfigureAwait(false);
        if (draft != null)
        {
            await draft.Delete(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    private static ComplianceTemplateModel Read(ControlTemplateDraft draft, int templateId)
    {
        var model = JsonSerializer.Deserialize<ComplianceTemplateModel>(draft.ModelJson) ?? new ComplianceTemplateModel();
        model.Id = templateId;
        return model;
    }

    private Task<ControlTemplateDraft?> LiveDraftAsync(int templateId, CancellationToken ct) =>
        dbContext.ControlTemplateDrafts
            .FirstOrDefaultAsync(x => x.ControlTemplateId == templateId && x.WorkflowState != Removed, ct);

    /// <summary>A live template that is not being created, or 404 (as part 2's service finds one).</summary>
    private async Task<ControlTemplate> LiveTemplateAsync(int templateId, CancellationToken ct) =>
        await dbContext.ControlTemplates.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == templateId && x.WorkflowState != Removed && x.CheckListId != 0, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.TemplateNotFound);

    private async Task UnlockedTemplateAsync(int templateId, CancellationToken ct)
    {
        if ((await LiveTemplateAsync(templateId, ct).ConfigureAwait(false)).IsLocked)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.TemplateLocked);
        }
    }
}
