#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceProperties;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationPropertiesService;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceProperties;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Slet ejendom" in "Compliance (ny)" › "Redigér ejendom" (EM-2, EJD-delete A). A property can be deleted only while
/// nothing uses it (<see cref="UsageAsync"/>); the delete itself is the old page's soft delete
/// (<see cref="IBackendConfigurationPropertiesService.Delete"/>), so the property's folders, entity lists, tag and
/// languages go the usual way. The old pages are unchanged.
/// </summary>
public sealed class CompliancePropertyDeleteService(
    BackendConfigurationPnDbContext db,
    IBackendConfigurationPropertiesService properties)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// The area every new property gets (BackendConfigurationPropertiesServiceHelper.Create): not a use.
    /// </summary>
    private const string LogbookAreaName = "00. Logbøger";

    /// <summary>
    /// What uses the property, in the order the dialog lists it; only the kinds in use, so none means free.
    /// </summary>
    public async Task<OperationDataResult<PropertyUsageModel>> UsageAsync(int id, CancellationToken ct = default)
    {
        await RequireLiveAsync(id, ct).ConfigureAwait(false);
        return new OperationDataResult<PropertyUsageModel>(true,
            new PropertyUsageModel { Items = await CountAsync(id, ct).ConfigureAwait(false) });
    }

    /// <summary>Refused while anything uses the property, also when the dialog's answer was stale.</summary>
    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        await RequireLiveAsync(id, ct).ConfigureAwait(false);
        if ((await CountAsync(id, ct).ConfigureAwait(false)).Count > 0)
        {
            throw ComplianceRequestException.BadRequest(CompliancePropertyErrors.InUse);
        }

        // Already localised by the old service.
        return await properties.Delete(id).ConfigureAwait(false);
    }

    private async Task RequireLiveAsync(int id, CancellationToken ct)
    {
        if (!await db.Properties.AnyAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(CompliancePropertyErrors.NotFound);
        }
    }

    private async Task<List<PropertyUsageItem>> CountAsync(int id, CancellationToken ct)
    {
        var liveRollouts = db.ControlRollouts.Where(r => r.WorkflowState != Removed).Select(r => r.Id);
        var logbookAreas = db.AreaTranslations.Where(t => t.Name == LogbookAreaName).Select(t => t.AreaId);

        // One count per statement: a property has few rows of each, and the dialog asks once when it opens.
        var counts = new (string Key, IQueryable<int> Rows)[]
        {
            (PropertyUsageKeys.Workers,
                db.PropertyWorkers.Where(x => x.PropertyId == id && x.WorkflowState != Removed).Select(x => x.Id)),
            (PropertyUsageKeys.Controls,
                db.ControlTaskLinks.Where(x => x.PropertyId == id && x.WorkflowState != Removed && x.ClosedAt == null)
                    .Select(x => x.Id)
                    .Concat(db.LogbookPlacements.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    .Concat(db.ControlOwnPointForms.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    .Concat(db.Compliances.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    // A logbook's entries outlive its placement; a report file is brought up to date until closed.
                    .Concat(db.LogbookEntries.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    .Concat(db.ControlReportFiles.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                             && x.ClosedAt == null)
                        .Select(x => x.Id))),
            (PropertyUsageKeys.Rollouts,
                db.ControlRolloutProperties.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                       && liveRollouts.Contains(x.ControlRolloutId))
                    .Select(x => x.Id)
                    .Concat(db.ControlSetupElements.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                               && liveRollouts.Contains(x.ControlRolloutId))
                        .Select(x => x.Id))
                    .Concat(db.SharedCalendarSets.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    .Concat(db.SharedCalendarLinks.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))),
            (PropertyUsageKeys.Areas,
                db.AreaProperties.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                             && !logbookAreas.Contains(x.AreaId))
                    .Select(x => x.Id)
                    .Concat(db.PropertyLocations.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                            && x.ClosedAt == null
                                                            && x.Kind != PropertyLocationKind.PropertyRoot)
                        .Select(x => x.Id))
                    .Concat(db.AdhocAreas.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))),
            (PropertyUsageKeys.AdhocTasks,
                db.AdhocTasks.Where(x => x.PropertyId == id && x.WorkflowState != Removed).Select(x => x.Id)),
            // The calendar's (eBoard's) tasks and the old task wizard's are area rules, with a live planning left
            // under a removed rule counted too; the work orders hang on the property's workers, also removed ones.
            // An empty board is not a use: the calendar makes one when it is first opened.
            (PropertyUsageKeys.Tasks,
                db.AreaRules.Where(x => x.PropertyId == id && x.WorkflowState != Removed).Select(x => x.Id)
                    .Concat(db.AreaRulePlannings.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                            && !db.AreaRules.Any(r => r.Id == x.AreaRuleId
                                                                && r.WorkflowState != Removed))
                        .Select(x => x.Id))
                    .Concat(db.WorkorderCases.Where(x => x.WorkflowState != Removed
                                                         && x.PropertyWorker.PropertyId == id)
                        .Select(x => x.Id))),
            (PropertyUsageKeys.Files,
                db.PropertyFiles.Where(x => x.PropertyId == id && x.WorkflowState != Removed).Select(x => x.Id)),
            (PropertyUsageKeys.TailBite,
                db.TailBiteProperties.Where(x => x.PropertyId == id && x.WorkflowState != Removed && x.Enabled)
                    .Select(x => x.Id)
                    .Concat(db.TailBiteRegistrations.Where(x => x.PropertyId == id && x.WorkflowState != Removed)
                        .Select(x => x.Id))
                    .Concat(db.TailBiteOutbreaks.Where(x => x.PropertyId == id && x.WorkflowState != Removed
                                                            && x.ClosedAt == null)
                        .Select(x => x.Id)))
        };

        var items = new List<PropertyUsageItem>();
        foreach (var (key, rows) in counts)
        {
            var count = await rows.CountAsync(ct).ConfigureAwait(false);
            if (count > 0)
            {
                items.Add(new PropertyUsageItem { Key = key, Count = count });
            }
        }

        return items;
    }
}
