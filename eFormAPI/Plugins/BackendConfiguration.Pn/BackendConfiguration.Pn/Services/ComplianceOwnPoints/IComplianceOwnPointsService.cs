#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceOwnPoints;

/// <summary>
/// A property's own points (C5): a second, hidden form on the same control, with a task of its own. Refusals are
/// thrown as <see cref="ComplianceTemplates.ComplianceRequestException"/> before anything is written.
/// </summary>
public interface IComplianceOwnPointsService
{
    /// <summary>
    /// The own-points template of a control, made when missing. <paramref name="linkId"/> is the control's main
    /// link; a second call returns the same template. 404 for a missing or non-main link, 409 for a closed control.
    /// </summary>
    Task<OperationDataResult<int>> CreateAsync(int linkId, CancellationToken ct = default);
}

/// <summary>
/// What part 2's template service asks of the own points when it saves a template. Registered only where the
/// control sets are; part 2's service takes it as an optional last constructor parameter.
/// </summary>
public interface IOwnPointsTemplateHook
{
    /// <summary>
    /// Refuses a field of an own-points template that is shown more often than the control's rhythm (400). Nothing
    /// for any other template.
    /// </summary>
    Task ValidateFieldsAsync(int templateId, IReadOnlyList<ComplianceFieldModel> fields, CancellationToken ct);

    /// <summary>
    /// After a save of an own-points template with fields: makes the own-points task when it is missing, following
    /// the main control. Returns the reason when the task could not be made (the form is saved all the same), else null.
    /// </summary>
    Task<string?> TemplateSavedAsync(int templateId, int fieldCount, CancellationToken ct);

    /// <summary>
    /// True for an own-points template whose task is live (its link, which sits on the main template's id, is not
    /// closed): such a template is neither deleted nor copied.
    /// </summary>
    Task<bool> OwnTaskIsLiveAsync(int templateId, CancellationToken ct);
}
