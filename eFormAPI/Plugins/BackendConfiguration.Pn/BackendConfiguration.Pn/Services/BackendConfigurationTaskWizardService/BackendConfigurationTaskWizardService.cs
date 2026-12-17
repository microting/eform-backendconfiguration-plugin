using Sentry;

namespace BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;

using BackendConfigurationLocalizationService;
using CalendarOccurrenceRetraction;
using EventDeployService;
using FieldFrequency;
using Infrastructure;
using Infrastructure.Enums;
using Infrastructure.Helpers;
using Infrastructure.Models.TaskWizard;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using ComplianceRollouts;
using TaskTranslation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public class BackendConfigurationTaskWizardService : IBackendConfigurationTaskWizardService, ITaskWizardCoreCreator
{
    private readonly IBackendConfigurationLocalizationService _localizationService;
    private readonly IUserService _userService;
    private readonly BackendConfigurationPnDbContext _backendConfigurationPnDbContext;
    private readonly IEFormCoreService _coreHelper;
    private readonly ItemsPlanningPnDbContext _itemsPlanningPnDbContext;
    private readonly IEventDeployService _eventDeployService;
    // #1123 — the ONE completed-aware retraction path. Both deactivation call
    // sites below used to carry their own line-for-line identical copy that
    // retracted EVERY occurrence, completed ones included (invariant R2), so
    // the helper is a dependency rather than a local method: the calendar
    // re-anchor path (#1122) has to reach the exact same code.
    private readonly ICalendarOccurrenceRetractionService _occurrenceRetractionService;
    private readonly ILogger<BackendConfigurationTaskWizardService> _logger;
    // #1384 — fills the assignees' missing languages before a save. Optional so the
    // fixtures that build the wizard by hand keep working; null means no translation.
    private readonly ITaskTranslationFiller _taskTranslationFiller;
    private readonly IRoundFieldsService _roundFieldsService;
    private const int CompletedStatus = 100;

    public BackendConfigurationTaskWizardService(
        IBackendConfigurationLocalizationService localizationService,
        IUserService userService,
        BackendConfigurationPnDbContext backendConfigurationPnDbContext,
        IEFormCoreService coreHelper,
        ItemsPlanningPnDbContext itemsPlanningPnDbContext,
        IEventDeployService eventDeployService,
        ICalendarOccurrenceRetractionService occurrenceRetractionService,
        ILogger<BackendConfigurationTaskWizardService> logger,
        ITaskTranslationFiller taskTranslationFiller = null,
        // Null when no field has a frequency: every round gets the whole form, as today.
        IRoundFieldsService roundFieldsService = null)
    {
        _localizationService = localizationService;
        _userService = userService;
        _backendConfigurationPnDbContext = backendConfigurationPnDbContext;
        _coreHelper = coreHelper;
        _itemsPlanningPnDbContext = itemsPlanningPnDbContext;
        _eventDeployService = eventDeployService;
        _occurrenceRetractionService = occurrenceRetractionService;
        _logger = logger;
        _taskTranslationFiller = taskTranslationFiller;
        _roundFieldsService = roundFieldsService;
    }


    /// <inheritdoc />
    public async Task<OperationDataResult<List<TaskWizardModel>>> Index(TaskWizardRequestModel request)
    {
        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var userLanguage = await _userService.GetCurrentUserLanguage();
            var areaId = await GetLogBooksAreaId();
            var query = _backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRule.AreaRuleTranslations)
                .Include(x => x.AreaRulePlanningTags)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.AreaRule.CreatedInGuide)
                .Where(x => x.AreaId == areaId)
                .AsNoTracking();

            // filtration
            if (request.Filters.PropertyIds.Any())
            {
                query = query.Where(x => request.Filters.PropertyIds.Contains(x.PropertyId));
            }

            if (request.Filters.FolderIds.Any())
            {
                query = query.Where(x => request.Filters.FolderIds.Contains(x.FolderId));
            }

            if (request.Filters.AssignToIds.Any())
            {
                query = query.Where(x =>
                    x.PlanningSites.Where(z => z.WorkflowState != Constants.WorkflowStates.Removed)
                        .Any(y => request.Filters.AssignToIds.Contains(y.SiteId)));
            }

            if (request.Filters.Status != null)
            {
                var booleanStatus = request.Filters.Status == TaskWizardStatuses.Active;
                query = query.Where(x => x.Status == booleanStatus);
            }

            if (request.Filters.TagIds.Any())
            {
                foreach (var tagId in request.Filters.TagIds)
                {
                    query = query.Where(x => x.AreaRulePlanningTags
                                                 .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                                                 .Any(y => y.ItemPlanningTagId == tagId) ||
                                             x.ItemPlanningTagId.HasValue && tagId == x.ItemPlanningTagId.Value);
                }
            }

            var itemPlanningTagIds = await query
                .SelectMany(x => x.AreaRulePlanningTags
                    .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(y => y.ItemPlanningTagId))
                .Distinct()
                .ToListAsync();
            itemPlanningTagIds.AddRange(await query
                .Where(x => x.ItemPlanningTagId.HasValue)
                .Select(x => x.ItemPlanningTagId.Value)
                .Distinct()
                .ToListAsync());

            var itemPlanningTags = await _itemsPlanningPnDbContext.PlanningTags
                .Where(x => itemPlanningTagIds.Contains(x.Id))
                .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => new
                {
                    x.Id,
                    x.Name
                })
                .ToListAsync();
            var itemPlanningTagNames = itemPlanningTags.ToDictionary(x => x.Id, x => x.Name);

            var areaRulePlannings = query.Select(x => new
            {
                x.CreatedAt,
                x.UpdatedAt,
                x.Id,
                PlanningSites = x.PlanningSites
                    .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(y => y.SiteId)
                    .ToList(),
                x.StartDate,
                x.ItemPlanningId,
                x.FolderId,
                x.AreaRule.EformId,
                x.AreaRule.CreatedInGuide,
                x.RepeatEvery,
                x.RepeatType,
                x.Status,
                TaskName = x.AreaRule.AreaRuleTranslations
                    .Where(y => y.LanguageId == userLanguage.Id)
                    .Select(y => y.Name)
                    .FirstOrDefault(),
                PropertyName = _backendConfigurationPnDbContext.Properties.Where(y => y.Id == x.PropertyId)
                    .Select(y => y.Name).FirstOrDefault(),

                Tags = x.AreaRulePlanningTags
                    .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(y => new CommonTagModel
                    {
                        Id = y.ItemPlanningTagId,
                        Name = itemPlanningTagNames.ContainsKey(y.ItemPlanningTagId)
                            ? itemPlanningTagNames[y.ItemPlanningTagId]
                            : ""
                    })
                    .ToList(),
                // add report tag to all tags
                TagReport = x.ItemPlanningTagId.HasValue
                    ? new CommonTagModel
                    {
                        Id = x.ItemPlanningTagId.Value,
                        Name = itemPlanningTagNames.ContainsKey(x.ItemPlanningTagId.Value)
                            ? itemPlanningTagNames[x.ItemPlanningTagId.Value]
                            : ""
                    }
                    : null
            }).ToList();

            // add eForm names, folder names and site names
            var eformNamesQuery = await sdkDbContext.CheckListTranslations
                .Where(x => x.LanguageId == userLanguage.Id)
                .Where(x => areaRulePlannings.Select(y => (int)y.EformId).Distinct().Contains(x.CheckListId))
                .Select(x => new { x.CheckListId, x.Text })
                .ToListAsync();

            var folderNamesQuery = await sdkDbContext.FolderTranslations
                .Where(x => x.LanguageId == userLanguage.Id)
                .Where(x => areaRulePlannings.Select(y => y.FolderId).Distinct().Contains(x.FolderId))
                .Select(x => new { x.FolderId, x.Name })
                .ToListAsync();

            var siteIds = areaRulePlannings.SelectMany(y => y.PlanningSites).Distinct().ToList();

            var siteNamesQuery = await sdkDbContext.Sites
                .Where(x => siteIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Name })
                .OrderBy(x => x.Name)
                .ToListAsync();

            var fulfilledQuery = areaRulePlannings
                .Select(areaRule => new TaskWizardModel
                {
                    CreatedAt = areaRule.CreatedAt,
                    UpdatedAt = areaRule.UpdatedAt,
                    StartDate = (DateTime)areaRule.StartDate,
                    RepeatType = (RepeatType)areaRule.RepeatType,
                    RepeatEvery = (int)areaRule.RepeatEvery,
                    Status = areaRule.Status ? TaskWizardStatuses.Active : TaskWizardStatuses.NotActive,
                    TaskName = areaRule.TaskName,
                    Id = areaRule.Id,
                    Property = areaRule.PropertyName,
                    Tags = areaRule.Tags.OrderBy(y => y.Name).ToList(),
                    TagReport = areaRule.TagReport,
                    AssignedTo = siteNamesQuery.Where(x => areaRule.PlanningSites.Contains(x.Id)).Select(x => x.Name)
                        .ToList(),
                    Eform = eformNamesQuery.Where(x => x.CheckListId == areaRule.EformId).Select(x => x.Text)
                        .FirstOrDefault(),
                    EformId = areaRule.EformId,
                    PlanningId = areaRule.ItemPlanningId,
                    Folder = folderNamesQuery.Where(x => x.FolderId == areaRule.FolderId).Select(x => x.Name)
                        .FirstOrDefault(),
                    CreatedInGuide = areaRule.CreatedInGuide
                })
                .AsQueryable();


            // sort
            var fulfilledList = QueryHelper.AddSortToQuery(fulfilledQuery, request.Pagination).ToList();

            return new OperationDataResult<List<TaskWizardModel>>(true, fulfilledList);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationDataResult<List<TaskWizardModel>>(false,
                _localizationService.GetString("ErrorWhileObtainingTasks"));
        }
    }

    /// <inheritdoc />
    public async Task<OperationDataResult<List<CommonDictionaryModel>>> GetProperties(bool fullNames)
    {
        try
        {
            var areaId = await GetLogBooksAreaId();

            var properties = await _backendConfigurationPnDbContext.Properties
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.AreaProperties.Select(y => y.AreaId).Contains(areaId))
                .Select(x => new CommonDictionaryModel
                {
                    Id = x.Id,
                    Name = fullNames ? $"{x.CVR} - {x.CHR} - {x.Name}" : x.Name,
                    Description = ""
                }).OrderBy(x => x.Name).AsNoTracking().ToListAsync().ConfigureAwait(false);
            return new OperationDataResult<List<CommonDictionaryModel>>(true, properties);
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            _logger.LogError(ex.Message);
            _logger.LogTrace(ex.StackTrace);
            return new OperationDataResult<List<CommonDictionaryModel>>(false,
                $"{_localizationService.GetString("ErrorWhileObtainingProperties")}: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<OperationDataResult<TaskWizardTaskModel>> GetTaskById(int id, bool compliance)
    {
        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var userLanguage = await _userService.GetCurrentUserLanguage();
            var currentUser = await _userService.GetCurrentUserAsync();
            var query = _backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.PlanningSites)
                .Include(x => x.AreaRule.AreaRuleTranslations)
                .Include(x => x.AreaRulePlanningTags)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Id == id)
                .AsNoTracking();
            var site = await sdkDbContext.Sites.SingleOrDefaultAsync(x =>
                x.Name == currentUser.FirstName + " " + currentUser.LastName
                && x.WorkflowState != Constants.WorkflowStates.Removed);

            if (!await query.Select(x => x.Id).AnyAsync())
            {
                return new OperationDataResult<TaskWizardTaskModel>(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            var areaRulePlanning = await query
                .Select(x => new TaskWizardTaskModel
                {
                    FolderId = x.FolderId,
                    EformId = (int)x.AreaRule.EformId,
                    Id = x.Id,
                    ComplianceEnabled = x.ComplianceEnabled,
                    AssignedTo = x.PlanningSites
                        .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(y => y.SiteId)
                        .ToList(),
                    PropertyId = x.PropertyId,
                    Translations = x.AreaRule.AreaRuleTranslations
                        .Select(y => new CommonTranslationsModel()
                            { Id = y.Id, LanguageId = y.LanguageId, Name = y.Name, Description = y.Description })
                        .ToList(),
                    RepeatEvery = (int)x.RepeatEvery,
                    StartDate = (DateTime)x.StartDate,
                    RepeatType = (RepeatType)x.RepeatType,
                    ItemPlanningTagId = x.ItemPlanningTagId,
                    Status = x.Status ? TaskWizardStatuses.Active : TaskWizardStatuses.NotActive,
                    Tags = x.AreaRulePlanningTags
                        .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(y => y.ItemPlanningTagId)
                        // .Where(y => !x.ItemPlanningTagId.HasValue || y != x.ItemPlanningTagId) // delete report tag from all tags
                        .ToList()
                })
                .FirstOrDefaultAsync();

            if (site != null && !areaRulePlanning.AssignedTo.Contains(site.Id) && compliance)
            {
                areaRulePlanning.AssignedTo.Add(site.Id);
            }

            var eFormName = await sdkDbContext.CheckListTranslations
                .Where(x => x.LanguageId == userLanguage.Id)
                .Where(x => areaRulePlanning.EformId == x.CheckListId)
                .Select(x => x.Text)
                .FirstOrDefaultAsync();

            areaRulePlanning.EformName = eFormName;

            return new OperationDataResult<TaskWizardTaskModel>(true, areaRulePlanning);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationDataResult<TaskWizardTaskModel>(false,
                _localizationService.GetString("ErrorWhileObtainingTask"));
        }
    }

    /// <summary>
    /// Derives the items-planning <c>Planning.DayOfMonth</c> from a start date per
    /// RepeatType. Month captures the day-of-month capped at 28 (so the rule fires
    /// every month even in February); Year keeps the real day (the renderer clamps
    /// to month length); every other type uses 1. Shared by the create and the two
    /// update/reactivation paths so an edit never regresses the day-of-month (#938).
    /// </summary>
    internal static int DeriveDayOfMonth(RepeatType repeatType, DateTime startDate)
    {
        switch (repeatType)
        {
            case RepeatType.Month:
                var dayOfMonth = startDate.Day;
                return dayOfMonth > 28 ? 28 : dayOfMonth;
            case RepeatType.Year:
                return startDate.Day;
            default:
                return 1;
        }
    }

    /// <inheritdoc />
    public async Task<OperationResult> CreateTask(TaskWizardCreateModel createModel) =>
        (await CreateTaskCoreAsync(createModel)).Result;

    /// <inheritdoc />
    public async Task<(OperationResult Result, int AreaRulePlanningId)> CreateTaskCoreAsync(
        TaskWizardCreateModel createModel)
    {
        if (createModel.FolderId == null)
        {
            return (new OperationResult(false,
                _localizationService.GetString("FolderIsRequired")), 0);
        }

        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();

            // Remap each translate's LanguageId to the real SDK Languages.Id before it is persisted
            // into PlanningNameTranslation and AreaRuleTranslations below. The calendar modal
            // hardcodes the Danish source title to app-locale id 1, which is not a valid SDK id and
            // would otherwise store the title under a language no reader ever queries (blank title).
            await AreaRuleLanguageHelper
                .RemapCommonTranslationLanguageIdsAsync(createModel.Translates, sdkDbContext, _logger)
                .ConfigureAwait(false);

            // #1384 — before anything is persisted, so the planning name and the area
            // rule both carry the filled languages.
            await FillMissingTranslationsAsync(createModel, []).ConfigureAwait(false);

            var eformName = sdkDbContext.CheckListTranslations
                .Where(x => x.CheckListId == createModel.EformId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Text)
                .FirstOrDefault();

            var ct = await sdkDbContext.CheckLists.FirstAsync(x => x.Id == createModel.EformId);
            ct.IsDoneAtEditable = true;
            await ct.Update(sdkDbContext).ConfigureAwait(false);

            var folderName = sdkDbContext.FolderTranslations
                .Where(x => x.FolderId == createModel.FolderId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Name)
                .FirstOrDefault();

            // #1385 — one PlanningSites row per site, even if the client repeats an id.
            createModel.Sites = createModel.Sites.Distinct().ToList();

            // A task nobody can perform is saved inactive. A team is an assignee
            // too: its members are expanded at deploy time (#1295), so a
            // team-only calendar task keeps the status the user chose (#1322),
            // even while the team has no live member on the property.
            if (createModel.Status == TaskWizardStatuses.Active && createModel.Sites.Count == 0 && !createModel.HasWorkerTags)
            {
                createModel.Status = TaskWizardStatuses.NotActive;
            }

            // #1122 — NOTE, deliberately left as-is. This rounds a StartDate
            // carrying any time-of-day UP to the next midnight, so 01.01 15:30
            // lands on 02.01, and the DayOfWeek/DayOfMonth derived just below
            // come from the SHIFTED day. Now that the past-date guards are gone
            // this is reachable with a past date too. It is NOT neutralised
            // here because the rule is unchanged for future dates and altering
            // it is a product decision belonging to #1122 §1/§4, not to the
            // backfill. Both calendar entry points (CreateTask / UpdateTask)
            // are already immune: NormalizeStartDateToLocalDay hands the wizard
            // an exact midnight, so the branch below never fires for them. And
            // the past-series backfill enumerates from the PERSISTED
            // planning.StartDate, never from a request model, so whatever this
            // writes is what gets backfilled — the calendar and the overdue
            // rows can never disagree about which day the series starts.
            if (createModel.StartDate != null)
            {
                if (createModel.StartDate!.Value.Hour != 0)
                {
                    createModel.StartDate = createModel.StartDate.Value.AddHours(24 - createModel.StartDate.Value.Hour);
                }
            }
            else
            {
                createModel.StartDate = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day,
                    0, 0, 0);
            }

            // Anchor the items-planning scheduler to the start date's weekday for
            // every RepeatType, not just Week. The scheduler uses Planning.DayOfWeek
            // to compute NextExecutionTime; a hard-coded Monday default pulled
            // yearly/monthly tasks back to the Monday of the start week (#925).
            var dayOfWeek = createModel.StartDate.Value.DayOfWeek;
            var dayOfMonth = DeriveDayOfMonth(createModel.RepeatType, createModel.StartDate.Value);

            // create planning
            var planning = new Planning
            {
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                IsEditable = false,
                Enabled = createModel.Status == TaskWizardStatuses.Active,
                IsLocked = true,
                IsHidden = false,
                StartDate = (DateTime)createModel.StartDate,
                RepeatType = (Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType)createModel.RepeatType,
                RelatedEFormId = createModel.EformId,
                RelatedEFormName = eformName,
                RepeatEvery = createModel.RepeatEvery,
                SdkFolderId = createModel.FolderId,
                SdkFolderName = folderName,
                ShowExpireDate = true,
                DayOfWeek = dayOfWeek,
                DayOfMonth = dayOfMonth,
                UpdatedByUserId = _userService.UserId,
                CreatedByUserId = _userService.UserId,
                ReportGroupPlanningTagId = createModel.ItemPlanningTagId
            };


            await planning.Create(_itemsPlanningPnDbContext);

            foreach (var planningSite in createModel.Sites.Select(assignedSite =>
                         new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite
                         {
                             SiteId = assignedSite,
                             PlanningId = planning.Id,
                             CreatedByUserId = _userService.UserId,
                             UpdatedByUserId = _userService.UserId
                         }))
            {
                await planningSite.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);
            }

            var propertyItemPlanningTagId = await _backendConfigurationPnDbContext.Properties
                .Where(x => x.Id == createModel.PropertyId)
                .Select(x => x.ItemPlanningTagId)
                .FirstAsync();

            var tagIds = createModel.TagIds.Distinct().ToList(); // ToList() need for not update createModel.TagIds
            tagIds.Add(propertyItemPlanningTagId);
            if (createModel.ItemPlanningTagId.HasValue)
            {
                tagIds.Add(createModel.ItemPlanningTagId.Value);
            }

            foreach (var planningsTags in tagIds.Select(tagId => new PlanningsTags
                     {
                         PlanningId = planning.Id,
                         PlanningTagId = tagId,
                         CreatedByUserId = _userService.UserId,
                         UpdatedByUserId = _userService.UserId
                     }))
            {
                await planningsTags.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);
            }

            foreach (var planningNameTranslation in createModel.Translates.Select(translationsModel =>
                         new PlanningNameTranslation
                         {
                             PlanningId = planning.Id,
                             LanguageId = translationsModel.LanguageId,
                             Name = translationsModel.Name,
                             CreatedByUserId = _userService.UserId,
                             UpdatedByUserId = _userService.UserId
                         }))
            {
                await planningNameTranslation.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);
            }

            var areaId = await GetLogBooksAreaId();
            // create area rule with translations and area rule plannings
            var areRule = new AreaRule
            {
                CreatedInGuide = true,
                CreatedAt = planning.CreatedAt,
                UpdatedAt = planning.UpdatedAt,
                AreaId = areaId,
                AreaRuleTranslations = createModel.Translates
                    .Select(t => new AreaRuleTranslation
                    {
                        Name = t.Name,
                        Description = t.Description,
                        LanguageId = t.LanguageId,
                        UpdatedByUserId = _userService.UserId,
                        CreatedByUserId = _userService.UserId
                    })
                    .ToList(),
                EformId = createModel.EformId,
                EformName = eformName,
                PropertyId = createModel.PropertyId,
                FolderId = (int)createModel.FolderId,
                FolderName = folderName,
                RepeatEvery = createModel.RepeatEvery,
                RepeatType = (int?)createModel.RepeatType,
                Notifications = true,
                NotificationsModifiable = false,
                ComplianceEnabled = createModel.ComplianceEnabled,
                AreaRulesPlannings =
                [
                    new()
                    {
                        CreatedAt = planning.CreatedAt,
                        UpdatedAt = planning.UpdatedAt,
                        AreaId = areaId,
                        FolderId = (int)createModel.FolderId,
                        ItemPlanningId = planning.Id,
                        ComplianceEnabled = createModel.ComplianceEnabled,
                        PlanningSites = createModel.Sites
                            .Select(x =>
                                new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite
                                {
                                    AreaId = areaId,
                                    SiteId = x,
                                    Status = 0,
                                    UpdatedByUserId = _userService.UserId,
                                    CreatedByUserId = _userService.UserId
                                })
                            .ToList(),
                        Status = createModel.Status == TaskWizardStatuses.Active,
                        StartDate = createModel.StartDate,
                        SendNotifications = true,
                        RepeatEvery = createModel.RepeatEvery,
                        RepeatType = (int?)createModel.RepeatType,
                        PropertyId = createModel.PropertyId,
                        ItemPlanningTagId = createModel.ItemPlanningTagId, // This is the report table header tag
                        UpdatedByUserId = _userService.UserId,
                        CreatedByUserId = _userService.UserId,
                        AreaRulePlanningTags = createModel.TagIds.Distinct()
                            .ToList() // These are the tags for filtering
                            .Select(x => new AreaRulePlanningTag
                            {
                                ItemPlanningTagId = x,
                                UpdatedByUserId = _userService.UserId,
                                CreatedByUserId = _userService.UserId
                            })
                            .ToList()
                    }
                ],
                UpdatedByUserId = _userService.UserId,
                CreatedByUserId = _userService.UserId
            };
            await areRule.Create(_backendConfigurationPnDbContext);

            // Defect C in #935 — do NOT call PairItemWithSiteHelper.Pair from the
            // create path. Pair writes a PlanningCase + PlanningCaseSite AND calls
            // sdkCore.CaseCreate for each assignee, which then duplicates with
            // EventDeployService.EnsureDeployedAsync on the worker's first sync.
            // With defects A and B fixed, EventDeployService is the single owner
            // of the SDK case lifecycle for newly-created tasks.

            return (new OperationResult(true, SavedMessage("TaskCreatedSuccessful", createModel)),
                areRule.AreaRulesPlannings[0].Id);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return (new OperationResult(false,
                _localizationService.GetString("ErrorWhileCreatingTask")), 0);
        }
    }

    /// <summary>
    /// Deactivates every listed task (#1123). Four writes per task, in this order:
    /// Planning.Enabled = false, retract the OPEN occurrences, AreaRulePlanning.Status
    /// = false, drop the items-planning PlanningSite rows.
    ///
    /// The retraction itself is delegated to <see cref="ICalendarOccurrenceRetractionService"/>
    /// — the same helper the deactivate branch of <see cref="UpdateTask"/> now calls.
    /// The hand-rolled loop that used to live here (and, verbatim, there) soft-deleted
    /// EVERY non-removed Compliance row for the planning and CaseDeleted EVERY
    /// PlanningCaseSite with no completion filter at all, which violates invariant R2:
    /// a completed occurrence's Compliance row is the only DB link between its rotation
    /// date and the answered SDK case, so removing it permanently breaks DoneByName /
    /// DoneAt rendering for that date. Every other selective path in this codebase
    /// guards on completion; these two did not, and a batch action multiplies the loss
    /// across the whole selection.
    ///
    /// fromDate is null on purpose: deactivating a task retracts its WHOLE open series,
    /// past occurrences included (unlike #1122's re-anchor, which is bounded).
    ///
    /// Scope note — the occurrence helper is occurrence-driven (it walks Compliance rows)
    /// where the old loop was planning-driven (it walked every PlanningCase of the
    /// planning), so on its own it cannot see a deployed PlanningCaseSite that has NO
    /// Compliance row, and such a case would have stayed live on the worker's device after
    /// deactivation. A second, deactivate-only pass —
    /// RetractDeployedCasesWithoutComplianceAsync — closes that gap. It reuses the old
    /// planning-driven row selection but adds the completion guard the old code lacked,
    /// judging completion from the SDK case's own Status/DoneAt (there is no Compliance
    /// row, hence no deadline, to judge against). It is a SEPARATE method because #1122's
    /// bounded fromDate call must never pick up rows that have no date to bound.
    /// The two passes cannot double-handle a row: the sweep skips every PlanningCaseSite
    /// whose SDK case any Compliance row of this planning references.
    ///
    /// Per-task try/catch: this method previously had no error handling whatsoever, so a
    /// single missing or malformed id threw straight out of the loop and silently abandoned
    /// every task after it — with the earlier ones already half-written. Each task is now
    /// independent and failures are reported, mirroring
    /// BackendConfigurationTaskListService.RunPerTask/Aggregate.
    /// </summary>
    public async Task<OperationResult> DeactivateList(List<int> ids)
    {
        var failures = new List<string>();

        foreach (var id in ids)
        {
            try
            {
                var areaRulePlanning = await _backendConfigurationPnDbContext.AreaRulePlannings
                    .Where(x => x.Id == id)
                    .Include(x => x.PlanningSites.Where(y => y.WorkflowState != Constants.WorkflowStates.Removed))
                    .FirstOrDefaultAsync(x => x.WorkflowState != Constants.WorkflowStates.Removed);

                if (areaRulePlanning == null)
                {
                    // Previously an unhandled NullReferenceException on the very next
                    // line, which aborted the whole batch.
                    failures.Add($"#{id}: {_localizationService.GetString("TaskNotFound")}");
                    continue;
                }

                var planning = await _itemsPlanningPnDbContext.Plannings
                    .Where(x => x.Id == areaRulePlanning.ItemPlanningId)
                    .Include(x => x.NameTranslations)
                    .Include(x => x.PlanningsTags)
                    .Include(x => x.PlanningSites)
                    .FirstOrDefaultAsync(x => x.WorkflowState != Constants.WorkflowStates.Removed);

                if (planning == null)
                {
                    // Was `FirstAsync`, i.e. an InvalidOperationException that took the
                    // rest of the batch with it.
                    failures.Add($"#{id}: {_localizationService.GetString("TaskNotFound")}");
                    continue;
                }

                planning.Enabled = false;
                await planning.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);

                // Replaces the Compliance sweep + the PlanningCase/PlanningCaseSite
                // CaseDelete loop. Per-row CaseDelete failures are isolated inside the
                // helper (reported as Failed) and leave the row re-runnable, so one
                // unreachable cloud case no longer aborts the task, let alone the batch.
                var retraction = await _occurrenceRetractionService
                    .RetractNonCompletedOccurrencesAsync(areaRulePlanning)
                    .ConfigureAwait(false);

                // Second pass, deactivate-only: the orphans the occurrence pass
                // structurally cannot reach — deployed PlanningCaseSites with no
                // Compliance row. Without this a case with no Compliance row stays
                // live on the worker's device after the admin deactivates the task.
                // Same completion guard, so it is NOT a return to the pre-#1123
                // sweep. Runs AFTER the occurrence pass so anything that pass
                // handled is already excluded; see the helper's doc comment for why
                // this must never be folded into #1122's bounded call.
                var orphanSweep = await _occurrenceRetractionService
                    .RetractDeployedCasesWithoutComplianceAsync(areaRulePlanning)
                    .ConfigureAwait(false);

                _logger.LogInformation(
                    "DeactivateList: AreaRulePlanning {ArpId} — {Retracted} occurrence(s) retracted, {Preserved} completed preserved, {Failed} failed; orphan sweep {OrphanRetracted}/{OrphanPreserved}/{OrphanFailed}",
                    areaRulePlanning.Id, retraction.Retracted, retraction.CompletedPreserved, retraction.Failed,
                    orphanSweep.Retracted, orphanSweep.CompletedPreserved, orphanSweep.Failed);

                areaRulePlanning.Status = false;
                await areaRulePlanning.Update(_backendConfigurationPnDbContext)
                    .ConfigureAwait(false);

                // NOT the helper's job, and deliberately kept here: these are the
                // ITEMS-PLANNING PlanningSite rows the scheduler deploys from. BC's own
                // AreaRulePlanning.PlanningSites are untouched, which is what lets a
                // later reactivation round-trip the assignees.
                var planningSites =
                    await _itemsPlanningPnDbContext.PlanningSites.Where(x => x.PlanningId == planning.Id).ToListAsync()
                        .ConfigureAwait(false);

                foreach (var planningSite in planningSites)
                {
                    await planningSite.Delete(_itemsPlanningPnDbContext).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                SentrySdk.CaptureException(e);
                _logger.LogError(e, "DeactivateList failed for AreaRulePlanning {ArpId}", id);
                failures.Add($"#{id}: {e.Message}");
            }
        }

        if (failures.Count == 0)
        {
            return new OperationResult(true, _localizationService.GetString("TasksDeactivatedSuccessful"));
        }

        var ok = ids.Count - failures.Count;
        return new OperationResult(ok > 0,
            $"{_localizationService.GetString("PartiallyCompleted")} {ok}/{ids.Count}. {string.Join("; ", failures)}");
    }

    /// <inheritdoc />
    public async Task<OperationResult> UpdateTask(TaskWizardCreateModel updateModel)
    {
        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();

            // Remap each translate's LanguageId to the real SDK Languages.Id before it is persisted
            // into AreaRuleTranslations and PlanningNameTranslation below (same fix as CreateTask).
            await AreaRuleLanguageHelper
                .RemapCommonTranslationLanguageIdsAsync(updateModel.Translates, sdkDbContext, _logger)
                .ConfigureAwait(false);

            var eformName = sdkDbContext.CheckListTranslations
                .Where(x => x.CheckListId == updateModel.EformId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Text)
                .FirstOrDefault();
            var folderName = sdkDbContext.FolderTranslations
                .Where(x => x.FolderId == updateModel.FolderId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Name)
                .FirstOrDefault();

            var areaRulePlanning = _backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == updateModel.Id)
                .Include(z => z.AreaRule)
                .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites.Where(y => y.WorkflowState != Constants.WorkflowStates.Removed))
                .FirstOrDefault(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (areaRulePlanning == null)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            // #1384 — before the upserts below. A language the request leaves out keeps
            // its stored text; only a language empty in both is translated.
            await FillMissingTranslationsAsync(updateModel, areaRulePlanning.AreaRule.AreaRuleTranslations.ToList())
                .ConfigureAwait(false);

            // Same rule as CreateTask: only a task with neither sites nor a team
            // is downgraded (#1322).
            if (updateModel.Status == TaskWizardStatuses.Active && updateModel.Sites.Count == 0 && !updateModel.HasWorkerTags)
            {
                updateModel.Status = TaskWizardStatuses.NotActive;
            }

            // #1122 — same midnight-rounding note as in CreateTask above; left
            // deliberately unchanged for the same reasons.
            if (updateModel.StartDate != null)
            {
                if (updateModel.StartDate!.Value.Hour != 0)
                {
                    updateModel.StartDate = updateModel.StartDate.Value.AddHours(24 - updateModel.StartDate.Value.Hour);
                }
            }
            else
            {
                updateModel.StartDate = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day,
                    0, 0, 0);
            }

            var currentSiteIds = areaRulePlanning.PlanningSites.Select(ps => ps.SiteId).ToList();
            var sitesToAdd = updateModel.Sites.Except(currentSiteIds).ToList();
            var sitesToRemove = currentSiteIds.Except(updateModel.Sites).ToList();

            var areaId = await GetLogBooksAreaId();

            // The eForm currently deployed for this event, captured BEFORE the
            // AreaRule overwrite below. When it differs from the incoming one,
            // every already-deployed but not-yet-completed occurrence still
            // carries the OLD eForm in its SDK case, so it must be repaired
            // after the AreaRule/Planning writes are saved (see the end of this
            // method). Both surfaces (calendar + task wizard) write these rows,
            // so detecting here covers both.
            var oldEformId = areaRulePlanning.AreaRule.EformId;

            // An EformId of 0 on the wire means "no eForm supplied", NOT "clear
            // the eForm on this task". The calendar edit modal's eForm control is
            // `number | null` and a cleared select serialises to 0, and the
            // scope="this" path already defines 0 that way
            // (BackendConfigurationCalendarService.UpdateTaskThisOccurrence:
            // `if (updateModel.EformId > 0 && currentEformId != updateModel.EformId)`).
            // Writing the 0 through — which is what the unconditional AreaRule
            // assignment below used to do — produced a task the calendar renders
            // with NO eForm while every already-deployed occurrence still
            // completes with the old one, because nothing retracts those cases.
            // Keeping the current eForm is the only non-destructive resolution
            // that leaves display and completion agreeing; deliberately clearing
            // an eForm is not a supported edit (an EformId-less task can never
            // deploy — every deploy path refuses eformId <= 0).
            if (updateModel.EformId <= 0 && oldEformId is > 0)
            {
                _logger.LogWarning(
                    "BackendConfigurationTaskWizardService.UpdateTask: task {AreaRulePlanningId} was saved with EformId {IncomingEformId}; keeping the current eForm {CurrentEformId} instead of clearing it.",
                    areaRulePlanning.Id, updateModel.EformId, oldEformId.Value);
                updateModel.EformId = oldEformId.Value;
                // eformName was resolved from the incoming (0) id above.
                eformName = sdkDbContext.CheckListTranslations
                    .Where(x => x.CheckListId == updateModel.EformId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => x.Text)
                    .FirstOrDefault();
            }

            // #1135 — a null FolderId on the wire means "no folder supplied",
            // NOT "move this task out of its folder". Same convention as the
            // EformId block directly above: the update models let the field be
            // absent, and every caller that has no folder picker to show simply
            // leaves it unset (the task-list edit modal sent `folderId: null`
            // on every save, and the calendar container sends null when its
            // Logbøger lookup fails rather than reusing the previous
            // property's folder — #1239). Both entity columns are
            // non-nullable `int`, so the unconditional `(int)` casts here and
            // on AreaRule below threw "Nullable object must have a value" and
            // the whole save failed.
            //
            // Falls back to the AreaRule's folder when the planning row has
            // none: older rows were created with AreaRulePlanning.FolderId
            // left at its 0 default while AreaRule.FolderId carried the real
            // one, and 0 is not a folder any SDK read resolves.
            //
            // `0` on the wire counts as unset for the same reason, matching
            // CreateTask's own `resolvedFolderId is null or 0` in
            // BackendConfigurationCalendarService — a pre-existing asymmetry
            // between create and update, not a new regression. It is reachable:
            // BackendConfigurationTaskListService.BuildUpdateModel copies
            // `FolderId = arp.FolderId` (a non-nullable `int`), so every
            // task-list batch action sends 0 for such a legacy row. Writing
            // that 0 through would destroy the real id still held on
            // AreaRule.FolderId and leave the row unhealable, since both
            // fallback candidates would then be 0.
            if (updateModel.FolderId is null or 0)
            {
                // May itself be 0 — a task that was never filed under a folder
                // is an ordinary shape, not an error. "Unchanged" is what the
                // fix promises, so an unresolvable folder must NOT refuse the
                // save; it makes every folder write below a no-op instead.
                var currentFolderId = areaRulePlanning.FolderId > 0
                    ? areaRulePlanning.FolderId
                    : areaRulePlanning.AreaRule.FolderId;

                _logger.LogWarning(
                    "BackendConfigurationTaskWizardService.UpdateTask: task {AreaRulePlanningId} was saved with FolderId {IncomingFolderId}; keeping the current folder {CurrentFolderId} instead of clearing it.",
                    areaRulePlanning.Id, updateModel.FolderId, currentFolderId);
                updateModel.FolderId = currentFolderId;
                // folderName was resolved from the incoming (null) id above.
                folderName = sdkDbContext.FolderTranslations
                    .Where(x => x.FolderId == updateModel.FolderId)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => x.Name)
                    .FirstOrDefault();
            }

            // Whether this save has a real folder to write. False only when the
            // task has none anywhere, and then EVERY folder write below is
            // skipped rather than given a 0.
            //
            // On AreaRulePlanning/AreaRule that is merely tidy — we only get
            // here when both are already 0, so writing 0 back would be a no-op.
            // On the linked Planning it is load-bearing:
            // Planning.SdkFolderId is NOT kept in lockstep with those two
            // columns. BackendConfigurationAreaRulePlanningsServiceHelper
            // overwrites it with a folder of its own AFTER
            // CreateItemPlanningObject has seeded it from areaRule.FolderId
            // (the chemicals/BMD path, :2240), so a Planning can legitimately
            // hold a real SdkFolderId while both ARP columns are 0. Writing 0
            // there would CLEAR that folder and orphan the planning's deploys.
            var hasResolvedFolder = updateModel.FolderId is > 0;

            // update area rule plannings and area rule with translations
            var oldStatus = areaRulePlanning.Status;
            var oldStartDate = areaRulePlanning.StartDate;
            if (hasResolvedFolder)
            {
                areaRulePlanning.FolderId = updateModel.FolderId!.Value;
            }
            areaRulePlanning.Status = updateModel.Status == TaskWizardStatuses.Active;
            areaRulePlanning.StartDate = updateModel.StartDate;
            areaRulePlanning.RepeatEvery = updateModel.RepeatEvery;
            areaRulePlanning.RepeatType = (int?)updateModel.RepeatType;
            areaRulePlanning.PropertyId = updateModel.PropertyId;
            var oldItemPlanningTagId = areaRulePlanning.ItemPlanningTagId;
            areaRulePlanning.ItemPlanningTagId = updateModel.ItemPlanningTagId;
            areaRulePlanning.UpdatedByUserId = _userService.UserId;
            areaRulePlanning.ComplianceEnabled = updateModel.ComplianceEnabled;
            areaRulePlanning.SendNotifications = true;
            await areaRulePlanning.Update(_backendConfigurationPnDbContext);

            if (areaRulePlanning.ItemPlanningId == 0)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            var planning = await _itemsPlanningPnDbContext.Plannings
                .Where(x => x.Id == areaRulePlanning.ItemPlanningId)
                .Include(x => x.NameTranslations)
                .Include(x => x.PlanningsTags)
                .Include(x => x.PlanningSites)
                .FirstAsync();

            foreach (var site in sitesToAdd
                         .Select(x =>
                             new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite
                             {
                                 SiteId = x,
                                 AreaRulePlanningsId = areaRulePlanning.Id,
                                 AreaId = areaId,
                                 AreaRuleId = areaRulePlanning.AreaId,
                                 CreatedByUserId = _userService.UserId,
                                 UpdatedByUserId = _userService.UserId
                             }))
            {
                await site.Create(_backendConfigurationPnDbContext);
            }

            if (planning.WorkflowState == Constants.WorkflowStates.Removed)
            {
                planning.WorkflowState = Constants.WorkflowStates.Created;
            }

            foreach (var site in sitesToRemove.Select(siteId =>
                         areaRulePlanning.PlanningSites.First(x => x.SiteId == siteId)))
            {
                site.UpdatedByUserId = _userService.UserId;
                await site.Delete(_backendConfigurationPnDbContext);
            }

            // update area rule
            areaRulePlanning.AreaRule.EformId = updateModel.EformId;
            areaRulePlanning.AreaRule.EformName = eformName;
            areaRulePlanning.AreaRule.PropertyId = updateModel.PropertyId;
            if (hasResolvedFolder)
            {
                areaRulePlanning.AreaRule.FolderId = updateModel.FolderId!.Value;
                areaRulePlanning.AreaRule.FolderName = folderName;
            }
            areaRulePlanning.AreaRule.RepeatEvery = updateModel.RepeatEvery;
            areaRulePlanning.AreaRule.RepeatType = (int?)updateModel.RepeatType;
            areaRulePlanning.AreaRule.UpdatedByUserId = _userService.UserId;
            areaRulePlanning.AreaRule.ComplianceEnabled = updateModel.ComplianceEnabled;
            if (!oldStatus && areaRulePlanning.Status)
            {
                areaRulePlanning.StartDate = updateModel.StartDate;
            }

            await areaRulePlanning.AreaRule.Update(_backendConfigurationPnDbContext);

            // Update or insert AreaRule translations.
            // Match by LanguageId rather than primary key — the frontend
            // doesn't round-trip translation Ids, so every incoming entry
            // has Id == null. The old code's Id-match therefore never hit
            // an existing row and inserted duplicates on every edit,
            // leaving the original row intact (and still fronting reads
            // because FirstOrDefault returns the lowest-Id row).
            foreach (var t in updateModel.Translates)
            {
                var existing = areaRulePlanning.AreaRule.AreaRuleTranslations
                    .FirstOrDefault(nt => nt.LanguageId == t.LanguageId
                        && nt.WorkflowState != Constants.WorkflowStates.Removed);
                if (existing != null)
                {
                    if (existing.Name != t.Name || existing.Description != t.Description)
                    {
                        existing.Name = t.Name;
                        existing.Description = t.Description;
                        existing.UpdatedByUserId = _userService.UserId;
                        await existing.Update(_backendConfigurationPnDbContext);
                    }
                }
                else
                {
                    await new AreaRuleTranslation
                    {
                        Name = t.Name,
                        Description = t.Description,
                        LanguageId = t.LanguageId,
                        AreaRuleId = areaRulePlanning.AreaRuleId,
                        CreatedByUserId = _userService.UserId,
                        UpdatedByUserId = _userService.UserId
                    }.Create(_backendConfigurationPnDbContext);
                }
            }

            switch (oldStatus)
            {
                // create item planning
                case false when areaRulePlanning.Status:
                {
                    planning.StartDate = updateModel.StartDate!.Value;
                    // Derive DayOfMonth/DayOfWeek from the start date per RepeatType
                    // (mirror the create path); hard-coding 1/Monday here regressed
                    // monthly & yearly render on edit/reactivation (#938, #925).
                    planning.DayOfMonth = DeriveDayOfMonth(updateModel.RepeatType, planning.StartDate);
                    planning.Enabled = true;
                    planning.DayOfWeek = planning.StartDate.DayOfWeek;
                    planning.RepeatEvery = updateModel.RepeatEvery;
                    planning.ReportGroupPlanningTagId = updateModel.ItemPlanningTagId;
                    if (hasResolvedFolder)
                    {
                        planning.SdkFolderName = folderName;
                        planning.SdkFolderId = updateModel.FolderId;
                    }
                    planning.ShowExpireDate = true;
                    // The eForm must be written in EVERY branch, not just the
                    // "still active" one: PairItemWithSiteHelper.Pair below
                    // deploys from updateModel.EformId, so a Planning left on
                    // the old RelatedEFormId would disagree with both the
                    // AreaRule and the freshly deployed cases.
                    planning.RelatedEFormId = updateModel.EformId;
                    planning.RelatedEFormName = eformName;
                    planning.RepeatType =
                        (Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType)updateModel.RepeatType;

                    areaRulePlanning = _backendConfigurationPnDbContext.AreaRulePlannings
                        .Where(x => x.Id == updateModel.Id)
                        .Include(x => x.PlanningSites.Where(y => y.WorkflowState != Constants.WorkflowStates.Removed))
                        .FirstOrDefault(x => x.WorkflowState != Constants.WorkflowStates.Removed);

                    foreach (var planningSite in areaRulePlanning.PlanningSites
                                 .Where(x => x.Status == 0)
                                 .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed))
                    {
                        planningSite.Status = 33;
                        planningSite.WorkflowState = Constants.WorkflowStates.Created;
                        await planningSite.Update(_backendConfigurationPnDbContext);
                    }

                    foreach (var planningSite in areaRulePlanning.PlanningSites
                                 .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed))
                    {
                        var itemsPlanningSite = await _itemsPlanningPnDbContext.PlanningSites.FirstOrDefaultAsync(x =>
                            x.PlanningId == planning.Id && x.SiteId == planningSite.SiteId);

                        if (itemsPlanningSite != null)
                        {
                            itemsPlanningSite.WorkflowState = Constants.WorkflowStates.Created;
                            await itemsPlanningSite.Update(_itemsPlanningPnDbContext);
                        }
                        else
                        {
                            await new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite
                            {
                                PlanningId = planning.Id,
                                SiteId = planningSite.SiteId,
                                CreatedByUserId = _userService.UserId,
                                UpdatedByUserId = _userService.UserId
                            }.Create(_itemsPlanningPnDbContext);
                        }
                    }

                    await planning.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);

                    // update planning tags
                    await UpdateTags(planning.Id, updateModel, areaRulePlanning.Id, oldItemPlanningTagId);
                    foreach (PlanningNameTranslation planningNameTranslation in planning.NameTranslations)
                    {
                        foreach (AreaRuleTranslation areaRuleTranslation in areaRulePlanning.AreaRule
                                     .AreaRuleTranslations)
                        {
                            if (planningNameTranslation.LanguageId == areaRuleTranslation.LanguageId)
                            {
                                planningNameTranslation.Name = areaRuleTranslation.Name;
                                await planningNameTranslation.Update(_itemsPlanningPnDbContext)
                                    .ConfigureAwait(false);
                            }
                        }
                    }

                    // #1384 — a language this save added (typed, or filled by the translation
                    // step) has no PlanningNameTranslation yet, and the loop above only updates
                    // existing rows. The device label reads it, so create it before Pair deploys.
                    var nameLanguageIds = planning.NameTranslations
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(x => x.LanguageId)
                        .ToHashSet();
                    foreach (var areaRuleTranslation in areaRulePlanning.AreaRule.AreaRuleTranslations
                                 .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed
                                             && !string.IsNullOrWhiteSpace(x.Name)
                                             && !nameLanguageIds.Contains(x.LanguageId)))
                    {
                        await new PlanningNameTranslation
                        {
                            Name = areaRuleTranslation.Name,
                            LanguageId = areaRuleTranslation.LanguageId,
                            PlanningId = planning.Id,
                            CreatedByUserId = _userService.UserId,
                            UpdatedByUserId = _userService.UserId
                        }.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);
                        nameLanguageIds.Add(areaRuleTranslation.LanguageId);
                    }

                    await PairItemWithSiteHelper.Pair(
                            areaRulePlanning.PlanningSites
                                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                                .Select(x => x.SiteId).ToList(),
                            updateModel.EformId,
                            planning.Id,
                            areaRulePlanning.AreaRule.FolderId, core, _itemsPlanningPnDbContext,
                            areaRulePlanning.UseStartDateAsStartOfPeriod, _localizationService)
                        .ConfigureAwait(false);
                    await areaRulePlanning.Update(_backendConfigurationPnDbContext)
                        .ConfigureAwait(false);
                    break;
                }
                // delete item planning but not delete task
                case true when !areaRulePlanning.Status:
                {

                    await UpdateTags(planning.Id, updateModel, areaRulePlanning.Id, oldItemPlanningTagId)
                        .ConfigureAwait(false);
                    planning.Enabled = false;
                    // #1298 — the report headline is mirrored in EVERY status
                    // branch: ARP.ItemPlanningTagId was written unconditionally
                    // above, and the old report groups by this column, so skipping
                    // it here left the two reports disagreeing for the task.
                    planning.ReportGroupPlanningTagId = updateModel.ItemPlanningTagId;
                    // Keep the eForm in sync even while deactivating, so a later
                    // reactivation starts from the edited eForm rather than the
                    // stale one.
                    planning.RelatedEFormId = updateModel.EformId;
                    planning.RelatedEFormName = eformName;
                    await planning.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);

                    // #1123 — was a line-for-line copy of DeactivateList's own
                    // hand-rolled retraction: a Compliance sweep with NO completion
                    // filter followed by a CaseDelete of every PlanningCaseSite and an
                    // unconditional PlanningCase -> Retracted. That destroyed completed
                    // history (invariant R2). Both call sites now share the one
                    // completed-aware helper; see DeactivateList's doc comment for the
                    // full rationale and for the occurrence-vs-planning scope note.
                    //
                    // fromDate null = the whole open series, past included: deactivating
                    // a task is not a bounded re-anchor.
                    var retraction = await _occurrenceRetractionService
                        .RetractNonCompletedOccurrencesAsync(areaRulePlanning)
                        .ConfigureAwait(false);

                    // Same orphan sweep as DeactivateList — this branch deactivates
                    // just as completely, so a deployed case with no Compliance row
                    // must be pulled here too. See DeactivateList for the rationale.
                    var orphanSweep = await _occurrenceRetractionService
                        .RetractDeployedCasesWithoutComplianceAsync(areaRulePlanning)
                        .ConfigureAwait(false);

                    _logger.LogInformation(
                        "UpdateTask deactivate: AreaRulePlanning {ArpId} — {Retracted} occurrence(s) retracted, {Preserved} completed preserved, {Failed} failed; orphan sweep {OrphanRetracted}/{OrphanPreserved}/{OrphanFailed}",
                        areaRulePlanning.Id, retraction.Retracted, retraction.CompletedPreserved, retraction.Failed,
                        orphanSweep.Retracted, orphanSweep.CompletedPreserved, orphanSweep.Failed);

                    areaRulePlanning.Status = false;
                    await areaRulePlanning.Update(_backendConfigurationPnDbContext)
                        .ConfigureAwait(false);

                    // NOT the helper's job — the ITEMS-PLANNING PlanningSite rows the
                    // scheduler deploys from. BC's own AreaRulePlanning.PlanningSites
                    // survive, which is what lets the reactivation branch above
                    // round-trip the assignees.
                    var planningSites =
                        await _itemsPlanningPnDbContext.PlanningSites.Where(x => x.PlanningId == planning.Id)
                            .ToListAsync().ConfigureAwait(false);

                    foreach (var planningSite in planningSites)
                    {
                        await planningSite.Delete(_itemsPlanningPnDbContext).ConfigureAwait(false);
                    }

                }

                    break;
                // update item planning
                case true when areaRulePlanning.Status:
                    // TODO, this is not possible to do, since the web interface does not allow to update active plannings
                {
                    planning.Enabled = areaRulePlanning.Status;
                    planning.PushMessageOnDeployment = areaRulePlanning.SendNotifications;
                    planning.StartDate = new DateTime((int)(areaRulePlanning.StartDate?.Year),
                        (int)(areaRulePlanning.StartDate?.Month), (int)(areaRulePlanning.StartDate?.Day), 0, 0, 0);
                    // Derive DayOfMonth/DayOfWeek from the start date per RepeatType
                    // (mirror the create path); hard-coding 1/Friday here regressed
                    // monthly & yearly render and misplaced weekly rules on update
                    // (#938, #925).
                    planning.DayOfMonth = DeriveDayOfMonth(updateModel.RepeatType, planning.StartDate);
                    planning.DayOfWeek = planning.StartDate.DayOfWeek;
                    planning.RepeatType =
                        (Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType)updateModel.RepeatType;
                    planning.RelatedEFormId = updateModel.EformId;
                    planning.RelatedEFormName = eformName;
                    planning.RepeatEvery = updateModel.RepeatEvery;
                    if (hasResolvedFolder)
                    {
                        planning.SdkFolderName = folderName;
                        planning.SdkFolderId = updateModel.FolderId;
                    }
                    planning.UpdatedByUserId = _userService.UserId;
                    planning.ReportGroupPlanningTagId = updateModel.ItemPlanningTagId;
                    planning.ShowExpireDate = true;
                    await planning.Update(_itemsPlanningPnDbContext);

                    // Update or insert planning name translations — mirror
                    // the AreaRule translation path: match by LanguageId
                    // instead of by Id (Id is always null from the client).
                    foreach (var t in updateModel.Translates)
                    {
                        var existing = planning.NameTranslations
                            .FirstOrDefault(nt => nt.LanguageId == t.LanguageId
                                && nt.WorkflowState != Constants.WorkflowStates.Removed);
                        if (existing != null)
                        {
                            if (existing.Name != t.Name)
                            {
                                existing.Name = t.Name;
                                existing.UpdatedByUserId = _userService.UserId;
                                await existing.Update(_itemsPlanningPnDbContext);
                            }
                        }
                        else
                        {
                            await new PlanningNameTranslation
                            {
                                Name = t.Name,
                                LanguageId = t.LanguageId,
                                PlanningId = planning.Id,
                                CreatedByUserId = _userService.UserId,
                                UpdatedByUserId = _userService.UserId
                            }.Create(_itemsPlanningPnDbContext);
                        }
                    }

                    // update planning tags
                    await UpdateTags(planning.Id, updateModel, areaRulePlanning.Id, oldItemPlanningTagId);

                    // update planning sites
                    currentSiteIds = planning.PlanningSites
                        .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed).Select(ps => ps.SiteId)
                        .ToList();

                    sitesToAdd = updateModel.Sites.Except(currentSiteIds).ToList();
                    foreach (var site in sitesToAdd
                                 .Select(x =>
                                     new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite
                                     {
                                         SiteId = x,
                                         PlanningId = planning.Id,
                                         CreatedByUserId = _userService.UserId,
                                         UpdatedByUserId = _userService.UserId
                                     }))
                    {
                        await site.Create(_itemsPlanningPnDbContext);
                    }

                    sitesToRemove = currentSiteIds.Except(updateModel.Sites).ToList();
                    var planningSitesToRemove =
                        await _itemsPlanningPnDbContext.PlanningSites
                            .Where(x => sitesToRemove.Contains(x.SiteId) && x.PlanningId == planning.Id).ToListAsync()
                            .ConfigureAwait(false);
                    foreach (var planningSite in planningSitesToRemove)
                    {
                        planningSite.UpdatedByUserId = _userService.UserId;
                        await planningSite.Delete(_itemsPlanningPnDbContext);
                        var planningCaseSites = await _itemsPlanningPnDbContext.PlanningCaseSites
                            .Where(x => x.PlanningId == planning.Id)
                            .Where(x => x.MicrotingSdkSiteId == planningSite.SiteId)
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .ToListAsync();

                        foreach (var planningCaseSite in planningCaseSites)
                        {
                            var result =
                                await sdkDbContext.Cases.SingleOrDefaultAsync(x =>
                                        x.Id == planningCaseSite.MicrotingSdkCaseId)
                                    .ConfigureAwait(false);
                            if (result is { MicrotingUid: not null })
                            {
                                await core.CaseDelete((int)result.MicrotingUid)
                                    .ConfigureAwait(false);
                            }
                            else
                            {
                                var clSites = await sdkDbContext.CheckListSites
                                    .SingleOrDefaultAsync(
                                        x =>
                                            x.Id == planningCaseSite.MicrotingCheckListSitId)
                                    .ConfigureAwait(false);

                                if (clSites != null)
                                {
                                    await core.CaseDelete(clSites.MicrotingUid)
                                        .ConfigureAwait(false);
                                }
                            }
                        }
                    }

                    await planning.Update(_itemsPlanningPnDbContext);

                    if (sitesToAdd.Count > 0)
                    {
                        await PairItemWithSiteHelper.Pair(
                            sitesToAdd,
                            updateModel.EformId,
                            planning.Id,
                            // Not `(int)`: the folder writes above are skipped
                            // for a task with no folder, so this can still be
                            // null. Same shape as
                            // BackendConfigurationAreaRulePlanningsServiceHelper:1010.
                            planning.SdkFolderId ?? 0, core, _itemsPlanningPnDbContext,
                            areaRulePlanning.UseStartDateAsStartOfPeriod, _localizationService);
                    }

                    await planning.Update(_itemsPlanningPnDbContext);
                }

                    break;
                // nothing to do, but update tags
                case false when !areaRulePlanning.Status:
                {
                    await UpdateTags(areaRulePlanning.ItemPlanningId, updateModel, areaRulePlanning.Id,
                        oldItemPlanningTagId, true);
                    // Inactive task: no deploy happens, but the Planning's eForm
                    // must still follow the AreaRule so activating it later
                    // deploys the edited eForm.
                    //
                    // COUPLING: this Update also flushes the
                    // "WorkflowState == Removed -> Created" revive performed
                    // above (it is the only SaveChanges this branch makes on the
                    // items-planning context). That is safe ONLY because every
                    // path that removes a Planning also leaves Enabled == false
                    // (DeleteTask -> planning.Delete after planning.Enabled =
                    // false at :634-635, and the deactivation branch above), so
                    // the revived row stays invisible to the scheduler. If a
                    // future path ever removes a Planning with Enabled == true,
                    // this line would silently resurrect it — guard the revive
                    // then, not this Update.
                    planning.RelatedEFormId = updateModel.EformId;
                    planning.RelatedEFormName = eformName;
                    // #1298 — keep the report headline mirrored while inactive,
                    // like the other three branches (see the deactivation branch).
                    // UpdateTags above already moved the PlanningsTags row; this is
                    // the column GenerateReportV2 groups by.
                    planning.ReportGroupPlanningTagId = updateModel.ItemPlanningTagId;
                    await planning.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                }
                    break;
            }

            // Propagate the eForm change to every already-deployed occurrence
            // that has not been completed yet. Runs AFTER the switch so the
            // AreaRule + Planning writes above are persisted first, and after
            // any (re)deploy the branches perform — a case just created with the
            // new eForm is skipped by the repair pass's idempotence check.
            //
            // NEVER for a task that is inactive after this save. The
            // deactivation branch (`case true when !areaRulePlanning.Status`)
            // retracts the OPEN occurrences, but by design leaves live
            // PlanningCaseSite rows behind: the ones belonging to COMPLETED
            // occurrences (frozen by R2) and any with no Compliance row at all
            // (#1123's occurrence-scoped retraction cannot judge those). And for
            // calendar-created cases the CaseDelete is a verified no-op
            // (CaseCreateLocalOnly assigns a synthetic MicrotingUid the cloud has
            // never seen), so those SDK Case rows stay live too. The repair
            // pass's sweep would happily pick any of them up and create a
            // BRAND-NEW live case, on the new eForm, for a task the user just
            // DEACTIVATED. The same holds for the "still inactive" branch: an
            // inactive task has nothing deployed that should be kept alive.
            if (oldEformId != updateModel.EformId && areaRulePlanning.Status)
            {
                await _eventDeployService.RepairEformForOpenOccurrencesAsync(
                        areaRulePlanning,
                        oldEformId ?? 0,
                        updateModel.EformId)
                    .ConfigureAwait(false);
            }

            // Resumed, or a new start date (which starts the field cycle over): the open rounds are worked out
            // again, so a round gains the fields of rounds that were not done.
            if (areaRulePlanning.Status && (!oldStatus || oldStartDate?.Date != areaRulePlanning.StartDate?.Date))
            {
                await _roundFieldsService.RecalculateOpenRoundsSafely(_backendConfigurationPnDbContext,
                        areaRulePlanning,
                        e => _logger.LogError(e, "Could not work out the open rounds' fields again for task {TaskId}",
                            areaRulePlanning.Id))
                    .ConfigureAwait(false);
            }

            return new OperationResult(true, SavedMessage("TaskUpdatedSuccessful", updateModel));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                _localizationService.GetString("ErrorWhileUpdatingTask"));
        }
    }


    /// <inheritdoc />
    public async Task<OperationResult> ApplyEformChangeToSeries(int areaRulePlanningId, int eformId)
    {
        try
        {
            if (eformId <= 0)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            var areaRulePlanning = await _backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.AreaRule)
                .FirstOrDefaultAsync(x => x.Id == areaRulePlanningId
                                          && x.WorkflowState != Constants.WorkflowStates.Removed);

            if (areaRulePlanning?.AreaRule == null)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            var oldEformId = areaRulePlanning.AreaRule.EformId;
            if (oldEformId == eformId)
            {
                // Nothing to do — keeps the caller free to invoke this
                // unconditionally.
                return new OperationResult(true);
            }

            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var eformName = sdkDbContext.CheckListTranslations
                .Where(x => x.CheckListId == eformId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.Text)
                .FirstOrDefault();

            areaRulePlanning.AreaRule.EformId = eformId;
            areaRulePlanning.AreaRule.EformName = eformName;
            areaRulePlanning.AreaRule.UpdatedByUserId = _userService.UserId;
            await areaRulePlanning.AreaRule.Update(_backendConfigurationPnDbContext);

            if (areaRulePlanning.ItemPlanningId != 0)
            {
                var planning = await _itemsPlanningPnDbContext.Plannings
                    .FirstOrDefaultAsync(x => x.Id == areaRulePlanning.ItemPlanningId
                                              && x.WorkflowState != Constants.WorkflowStates.Removed);
                if (planning != null)
                {
                    planning.RelatedEFormId = eformId;
                    planning.RelatedEFormName = eformName;
                    planning.UpdatedByUserId = _userService.UserId;
                    await planning.Update(_itemsPlanningPnDbContext);
                }
            }

            // Same rule as UpdateTask: an inactive task must never have cases
            // (re)created for it. Its PlanningCaseSites are left non-removed by
            // the deactivation branch, so the repair sweep would otherwise
            // revive them.
            if (areaRulePlanning.Status)
            {
                await _eventDeployService.RepairEformForOpenOccurrencesAsync(
                        areaRulePlanning,
                        oldEformId ?? 0,
                        eformId)
                    .ConfigureAwait(false);
            }

            return new OperationResult(true,
                _localizationService.GetString("TaskUpdatedSuccessful"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                _localizationService.GetString("ErrorWhileUpdatingTask"));
        }
    }


    /// <inheritdoc />
    public async Task<OperationResult> RepairEformMismatch(int areaRulePlanningId)
    {
        try
        {
            var areaRulePlanning = await _backendConfigurationPnDbContext.AreaRulePlannings
                .Include(x => x.AreaRule)
                .FirstOrDefaultAsync(x => x.Id == areaRulePlanningId
                                          && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (areaRulePlanning?.AreaRule == null)
            {
                return new OperationResult(false, _localizationService.GetString("TaskNotFound"));
            }

            // The task's own eForm is the source of truth: it is what the wizard, the task list
            // and the Compliance rows show. Refuse to move anything onto an eForm that cannot be
            // deployed (the repair pass would otherwise retract cases it cannot recreate).
            var targetEformId = areaRulePlanning.AreaRule.EformId ?? 0;
            var core = await _coreHelper.GetCore().ConfigureAwait(false);
            await using var sdkDbContext = core.DbContextHelper.GetDbContext();
            var targetIsUsable = targetEformId > 0 && await sdkDbContext.CheckLists
                .AsNoTracking()
                .AnyAsync(x => x.Id == targetEformId
                               && (x.ParentId == null || x.ParentId == 0)
                               && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (!targetIsUsable)
            {
                return new OperationResult(false,
                    _localizationService.GetString("EformMismatchTaskEformUnusable"));
            }

            int? oldEformId = null;
            var planningId = areaRulePlanning.ItemPlanningId;
            if (planningId > 0)
            {
                var planning = await _itemsPlanningPnDbContext.Plannings
                    .FirstOrDefaultAsync(x => x.Id == planningId
                                              && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ConfigureAwait(false);
                if (planning != null && planning.RelatedEFormId != targetEformId)
                {
                    oldEformId = planning.RelatedEFormId;
                    planning.RelatedEFormId = targetEformId;
                    planning.RelatedEFormName = await sdkDbContext.CheckListTranslations
                        .AsNoTracking()
                        .Where(x => x.CheckListId == targetEformId
                                    && x.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(x => x.Text)
                        .FirstOrDefaultAsync()
                        .ConfigureAwait(false);
                    planning.UpdatedByUserId = _userService.UserId;
                    await planning.Update(_itemsPlanningPnDbContext).ConfigureAwait(false);
                }
            }

            // Same rule as UpdateTask: never repair an inactive task. Its leftover
            // PlanningCaseSites would be revived by the repair sweep as brand-new live cases.
            if (!areaRulePlanning.Status)
            {
                return new OperationResult(true, _localizationService.GetString(
                    oldEformId.HasValue ? "EformMismatchPlanningSynced" : "EformMismatchNothingToRepair"));
            }

            // The Planning already matched: the old id can only be read off a case that is still
            // open and on another eForm. Retired overdue cases count (their Compliance row is
            // live and the compliance dialog renders the case's CheckListId).
            oldEformId ??= await FindOpenCaseEformNotOnAsync(planningId, targetEformId, sdkDbContext)
                .ConfigureAwait(false);
            if (!oldEformId.HasValue)
            {
                return new OperationResult(true,
                    _localizationService.GetString("EformMismatchNothingToRepair"));
            }

            await _eventDeployService.RepairEformForOpenOccurrencesAsync(
                    areaRulePlanning, oldEformId.Value, targetEformId)
                .ConfigureAwait(false);

            return new OperationResult(true, _localizationService.GetString("EformMismatchRepaired"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                _localizationService.GetString("ErrorWhileUpdatingTask"));
        }
    }

    /// <summary>
    /// The CheckListId of any open (not completed, not done) SDK case of the planning that is not
    /// on <paramref name="targetEformId"/>, or null. Cases are reached through the planning's live
    /// Compliance rows (any case state, so retired overdue entries count) and its live
    /// PlanningCaseSites (live cases only).
    /// </summary>
    private async Task<int?> FindOpenCaseEformNotOnAsync(int planningId, int targetEformId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        if (planningId <= 0)
        {
            return null;
        }

        var complianceCaseIds = await _backendConfigurationPnDbContext.Compliances
            .AsNoTracking()
            .Where(x => x.PlanningId == planningId
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.MicrotingSdkCaseId > 0)
            .Select(x => x.MicrotingSdkCaseId)
            .ToListAsync()
            .ConfigureAwait(false);
        var planningCaseSiteCaseIds = await _itemsPlanningPnDbContext.PlanningCaseSites
            .AsNoTracking()
            .Where(x => x.PlanningId == planningId
                        && x.MicrotingSdkCaseId > 0
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.WorkflowState != Constants.WorkflowStates.Retracted)
            .Select(x => x.MicrotingSdkCaseId)
            .ToListAsync()
            .ConfigureAwait(false);

        return await sdkDbContext.Cases
            .AsNoTracking()
            .Where(c => complianceCaseIds.Contains(c.Id)
                        || (planningCaseSiteCaseIds.Contains(c.Id)
                            && c.WorkflowState != Constants.WorkflowStates.Removed
                            && c.WorkflowState != Constants.WorkflowStates.Retracted))
            .Where(c => c.CheckListId != null
                        && c.CheckListId != targetEformId
                        && c.Status != CompletedStatus
                        && c.DoneAt == null)
            .Select(c => c.CheckListId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
    }


    /// <inheritdoc />
    public async Task<OperationResult> DeleteTask(int id)
    {
        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var areaRulePlanning = _backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == id)
                .Include(x => x.AreaRule)
                .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .FirstOrDefault(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (areaRulePlanning == null)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            // Retracts inline, at the point the rows are walked (the order this
            // method always had); a CaseDelete that throws stops the delete before
            // the AreaRule and AreaRulePlanning are removed.
            await SoftDeleteTaskRowsAsync(areaRulePlanning, sdkDbContext,
                uid => core.CaseDelete(uid)).ConfigureAwait(false);

            return new OperationResult(true, _localizationService.GetString("TaskDeletedSuccessful"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                _localizationService.GetString("ErrorWhileDeletingTask"));
        }
    }

    /// <summary>
    /// The DB soft-deletes of a task delete, shared by <see cref="DeleteTask"/> and
    /// <see cref="DeleteTaskDeferredRetraction"/>: the Planning, the PlanningSites, the
    /// tag links and calendar configuration, the AreaRule with its translations, the
    /// AreaRulePlanning and the planning's Compliances. Every deployed SDK case of the
    /// planning is handed to <paramref name="retractCase"/> (its MicrotingUid) at the
    /// point the cases are walked; null skips the walk.
    ///
    /// <para>#1376 — legacy rows: a row without a Planning (ItemPlanningId 0) or on a
    /// missing or removed one is still deleted; with ItemPlanningId 0 the PlanningCase
    /// and Compliance sweeps are skipped, because <c>PlanningId == 0</c> would match
    /// unrelated rows. Legacy area types (type 6, slurry tanks, pools) hang several
    /// plannings off ONE AreaRule, so the rule and its translations are only removed
    /// when no other live AreaRulePlanning uses it.</para>
    /// </summary>
    private async Task SoftDeleteTaskRowsAsync(AreaRulePlanning areaRulePlanning,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext, Func<int, Task> retractCase)
    {
        var hasPlanning = areaRulePlanning.ItemPlanningId != 0;
        if (hasPlanning)
        {
            var planning = await _itemsPlanningPnDbContext.Plannings
                .FirstOrDefaultAsync(x => x.Id == areaRulePlanning.ItemPlanningId
                                          && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ConfigureAwait(false);
            if (planning != null)
            {
                planning.UpdatedByUserId = _userService.UserId;
                await planning.Delete(_itemsPlanningPnDbContext);
            }
        }

        var areaRuleSharedWithLiveSibling = await _backendConfigurationPnDbContext.AreaRulePlannings
            .Where(x => x.AreaRuleId == areaRulePlanning.AreaRuleId && x.Id != areaRulePlanning.Id)
            .AnyAsync(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .ConfigureAwait(false);

        if (!areaRuleSharedWithLiveSibling)
        {
            foreach (var areaRuleAreaRuleTranslation in areaRulePlanning.AreaRule.AreaRuleTranslations)
            {
                areaRuleAreaRuleTranslation.UpdatedByUserId = _userService.UserId;
                await areaRuleAreaRuleTranslation.Delete(_backendConfigurationPnDbContext);
            }
        }

        foreach (var planningSite in areaRulePlanning.PlanningSites
                     .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed))
        {
            planningSite.UpdatedByUserId = _userService.UserId;
            await planningSite.Delete(_backendConfigurationPnDbContext);
        }

        var planningCases = hasPlanning && retractCase != null
            ? await _itemsPlanningPnDbContext.PlanningCases
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.PlanningId == areaRulePlanning.ItemPlanningId)
                .ToListAsync().ConfigureAwait(false)
            : [];

        foreach (var planningCase in planningCases)
        {
            var planningCaseSites = await _itemsPlanningPnDbContext.PlanningCaseSites
                .Where(x => x.PlanningCaseId == planningCase.Id)
                .Where(planningCaseSite => planningCaseSite.MicrotingSdkCaseId != 0 ||
                                           planningCaseSite.MicrotingCheckListSitId != 0)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync().ConfigureAwait(false);
            foreach (var planningCaseSite in planningCaseSites)
            {
                await retractCase!(await RetractionUidOfAsync(planningCaseSite, sdkDbContext).ConfigureAwait(false))
                    .ConfigureAwait(false);
            }
        }

        // #1376 — the row's own tag links and calendar configuration go with it, so
        // nothing keeps pointing at a removed task. After the retraction above: a
        // CaseDelete that throws leaves them live, so the delete can be retried.
        var arpTags = await _backendConfigurationPnDbContext.AreaRulePlanningTags
            .Where(x => x.AreaRulePlanningId == areaRulePlanning.Id
                        && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync().ConfigureAwait(false);
        foreach (var arpTag in arpTags)
        {
            arpTag.UpdatedByUserId = _userService.UserId;
            await arpTag.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);
        }

        var calendarConfigurations = await _backendConfigurationPnDbContext.CalendarConfigurations
            .Where(x => x.AreaRulePlanningId == areaRulePlanning.Id
                        && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync().ConfigureAwait(false);
        foreach (var calendarConfiguration in calendarConfigurations)
        {
            calendarConfiguration.UpdatedByUserId = _userService.UserId;
            await calendarConfiguration.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);
        }

        if (!areaRuleSharedWithLiveSibling)
        {
            areaRulePlanning.AreaRule.UpdatedByUserId = _userService.UserId;
            await areaRulePlanning.AreaRule.Delete(_backendConfigurationPnDbContext);
        }

        areaRulePlanning.UpdatedByUserId = _userService.UserId;
        await areaRulePlanning.Delete(_backendConfigurationPnDbContext);

        var complianceList = hasPlanning
            ? await _backendConfigurationPnDbContext.Compliances
                .Where(x => x.PlanningId == areaRulePlanning.ItemPlanningId
                            && x.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync().ConfigureAwait(false)
            : [];
        foreach (var compliance in complianceList)
        {
            await compliance.Delete(_backendConfigurationPnDbContext).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The MicrotingUid a task delete retracts for one deployment. The legacy Type9 shape
    /// (MicrotingSdkCaseId holds the CheckListSite's MicrotingUid, not a Cases.Id) is
    /// recognised first, as <c>BackendConfigurationPropertyAreasServiceHelper.ResolvePlannedCaseUidAsync</c>
    /// does, so its uid is never read as the id of an unrelated case. Otherwise the case's
    /// uid, falling back to the CheckListSite's. A linked CheckListSite that does not exist
    /// throws before any Cases lookup — the link is ambiguous, and its MicrotingSdkCaseId
    /// may be a legacy uid that names an unrelated case — which fails the delete before
    /// the calendar-side rows go.
    /// </summary>
    internal static async Task<int> RetractionUidOfAsync(
        Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningCaseSite planningCaseSite,
        Microting.eForm.Infrastructure.MicrotingDbContext sdkDbContext)
    {
        if (planningCaseSite.MicrotingCheckListSitId != 0)
        {
            var checkListSiteUid = await sdkDbContext.CheckListSites.AsNoTracking()
                .Where(x => x.Id == planningCaseSite.MicrotingCheckListSitId)
                .Select(x => (int?)x.MicrotingUid)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (checkListSiteUid == null)
            {
                throw new InvalidOperationException(
                    $"CheckListSite {planningCaseSite.MicrotingCheckListSitId} of the deployment does not exist; its link cannot be resolved safely");
            }
            if (checkListSiteUid == planningCaseSite.MicrotingSdkCaseId)
            {
                return checkListSiteUid.Value;
            }
        }

        var sdkCase = await sdkDbContext.Cases.SingleOrDefaultAsync(x => x.Id == planningCaseSite.MicrotingSdkCaseId)
            .ConfigureAwait(false);
        if (sdkCase is { MicrotingUid: { } uid })
        {
            return uid;
        }

        var checkListSite = await sdkDbContext.CheckListSites.SingleAsync(x =>
            x.Id == planningCaseSite.MicrotingCheckListSitId).ConfigureAwait(false);
        return checkListSite.MicrotingUid;
    }

    /// <summary>
    /// Batch/calendar variant of <see cref="DeleteTask"/>: performs the exact
    /// same DB soft-deletes, but the external device retraction
    /// (core.CaseDelete) — which can block for minutes in dev where no
    /// eform-core consumer drains the queue — is resolved synchronously and
    /// then executed fire-and-forget AFTER every DB row (including the
    /// AreaRulePlanning itself) is soft-deleted.
    ///
    /// This mirrors BackendConfigurationCompliancesService.UpdateFromCalendar
    /// (PR #1049), which made the same retraction fire-and-forget for the
    /// combined-complete modal. Retraction was already best-effort in DeleteTask
    /// (its result is never consumed), so this changes latency and ordering, not
    /// guarantees: the caller returns immediately, the task disappears from
    /// tasks/index straight away (all rows are already soft-deleted), and the
    /// SDK cases are retracted in the background.
    /// </summary>
    public async Task<OperationResult> DeleteTaskDeferredRetraction(int id, bool retractDeviceCases = true)
    {
        try
        {
            var core = await _coreHelper.GetCore();
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var areaRulePlanning = _backendConfigurationPnDbContext.AreaRulePlannings
                .Where(x => x.Id == id)
                .Include(x => x.AreaRule)
                .ThenInclude(x => x.AreaRuleTranslations)
                .Include(x => x.PlanningSites)
                .FirstOrDefault(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (areaRulePlanning == null)
            {
                return new OperationResult(false,
                    _localizationService.GetString("TaskNotFound"));
            }

            // Resolve the SDK case uids to retract SYNCHRONOUSLY (cheap local DB
            // reads), but do NOT call core.CaseDelete inline — that is the part
            // that blocks. Collect the uids and fire them off after all DB
            // soft-deletes. The DB writes are the ones DeleteTask makes.
            var microtingUidsToRetract = new List<int>();
            await SoftDeleteTaskRowsAsync(areaRulePlanning, sdkDbContext,
                retractDeviceCases
                    ? uid =>
                    {
                        microtingUidsToRetract.Add(uid);
                        return Task.CompletedTask;
                    }
                    : null).ConfigureAwait(false);

            // Every DB row is now soft-deleted; the task no longer appears in
            // tasks/index. Retract the SDK cases fire-and-forget with a fresh
            // core (external call, can block for minutes in dev). Mirrors
            // BackendConfigurationCompliancesService.UpdateFromCalendar.
            if (microtingUidsToRetract.Count > 0)
            {
                var uidsToRetract = microtingUidsToRetract;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var retractionCore = await _coreHelper.GetCore().ConfigureAwait(false);
                        foreach (var uid in uidsToRetract)
                        {
                            // Per-uid, so one device/case that cannot be retracted
                            // does not skip the remaining ones. Nobody is waiting on
                            // this result, so each failure is reported on its own with
                            // the uid and the task it belonged to — that pair is what a
                            // manual retraction needs.
                            try
                            {
                                await retractionCore.CaseDelete(uid).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                SentrySdk.CaptureException(ex);
                                _logger.LogError(ex,
                                    "BackendConfigurationTaskWizardService.DeleteTaskDeferredRetraction: background retraction failed for case {MicrotingUid} of task {AreaRulePlanningId}; the database rows are already removed, so this case must be retracted manually",
                                    uid, id);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        SentrySdk.CaptureException(ex);
                        _logger.LogError(ex,
                            "BackendConfigurationTaskWizardService.DeleteTaskDeferredRetraction: background retraction could not start for task {AreaRulePlanningId}; {CaseCount} case(s) were not retracted",
                            id, uidsToRetract.Count);
                        _logger.LogTrace(ex.StackTrace);
                    }
                });
            }

            return new OperationResult(true, _localizationService.GetString("TaskDeletedSuccessful"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            _logger.LogError(e, e.Message);
            _logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                _localizationService.GetString("ErrorWhileDeletingTask"));
        }
    }

    /// <summary>
    /// #1384 — machine-translates the Danish title and description into every language of
    /// the task's explicit sites that is still empty. Never fails the save: a missing or
    /// failing translator leaves the task in Danish and sets
    /// <see cref="TaskWizardCreateModel.TranslationsIncomplete"/>, which the result reports
    /// as a notice. Teams are filled after their links are written, by the reconciliation
    /// that every team-assigning path runs.
    /// </summary>
    private async Task FillMissingTranslationsAsync(TaskWizardCreateModel model,
        IReadOnlyCollection<AreaRuleTranslation> existing)
    {
        if (_taskTranslationFiller == null)
        {
            return;
        }

        try
        {
            model.TranslationsIncomplete = !await _taskTranslationFiller
                .FillMissingAsync(model.Translates, model.Sites, existing)
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not fill missing task translations; saving the sent texts only");
            model.TranslationsIncomplete = true;
        }
    }

    private string SavedMessage(string key, TaskWizardCreateModel model) =>
        TaskTranslationNotice.Append(_localizationService, _localizationService.GetString(key),
            model.TranslationsIncomplete);

    private async Task<int> GetLogBooksAreaId()
    {
        return await _backendConfigurationPnDbContext.AreaTranslations
            .Where(x => x.Name == "01. Log books")
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.AreaId)
            .FirstOrDefaultAsync();
    }

    private async Task<Planning> CreateItemPlanningObject(int eformId, string eformName, int folderId,
        TaskWizardCreateModel taskWizardCreateModel, int areaRuleId, int areaRulePlanningId)
    {
        var areaRule = await _backendConfigurationPnDbContext.AreaRules
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(x => x.Id == areaRuleId)
            .Include(x => x.Area)
            .FirstAsync();

        var propertyItemPlanningTagId = await _backendConfigurationPnDbContext.Properties
            .Where(x => x.Id == areaRule.PropertyId)
            .Select(x => x.ItemPlanningTagId)
            .FirstAsync().ConfigureAwait(false);
        var planning = new Planning
        {
            CreatedByUserId = _userService.UserId,
            Enabled = taskWizardCreateModel.Status == TaskWizardStatuses.Active,
            RelatedEFormId = eformId,
            RelatedEFormName = eformName,
            SdkFolderId = folderId,
            DaysBeforeRedeploymentPushMessageRepeat = false,
            DaysBeforeRedeploymentPushMessage = 5,
            PushMessageOnDeployment = true,
            StartDate = taskWizardCreateModel.StartDate.HasValue
                ? new DateTime(taskWizardCreateModel.StartDate.Value.Year, taskWizardCreateModel.StartDate.Value.Month,
                    taskWizardCreateModel.StartDate.Value.Day, 0, 0, 0)
                : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, 0, 0, 0),
            IsLocked = true,
            IsEditable = false,
            IsHidden = true
        };

        await planning.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);

        foreach (var planningSite in taskWizardCreateModel.Sites.Select(assignedSite =>
                     new Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite
                     {
                         SiteId = assignedSite,
                         PlanningId = planning.Id,
                         CreatedByUserId = _userService.UserId,
                         UpdatedByUserId = _userService.UserId
                     }))
        {
            await planningSite.Create(_itemsPlanningPnDbContext).ConfigureAwait(false);
        }

        var itemPlanningTagIdsForPairWithPlanning = new List<int>
            { areaRule.Area.ItemPlanningTagId, propertyItemPlanningTagId };

        if (taskWizardCreateModel.ItemPlanningTagId.HasValue)
        {
            itemPlanningTagIdsForPairWithPlanning.Add(taskWizardCreateModel.ItemPlanningTagId.Value);
        }

        foreach (var planningTag in itemPlanningTagIdsForPairWithPlanning.Select(x => new PlanningsTags
                 {
                     PlanningId = planning.Id,
                     PlanningTagId = x,
                     CreatedByUserId = _userService.UserId,
                     UpdatedByUserId = _userService.UserId
                 }))
        {
            await planningTag.Create(_itemsPlanningPnDbContext);

            var areaRulePlanningTag = await _backendConfigurationPnDbContext.AreaRulePlanningTags
                .Where(x => x.AreaRulePlanningId == areaRulePlanningId)
                .Where(x => x.ItemPlanningTagId == planningTag.PlanningTagId)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .FirstOrDefaultAsync();

            if (areaRulePlanningTag == null)
            {
                areaRulePlanningTag = new AreaRulePlanningTag
                {
                    AreaRulePlanningId = areaRulePlanningId,
                    ItemPlanningTagId = planningTag.PlanningTagId,
                    CreatedByUserId = _userService.UserId,
                    UpdatedByUserId = _userService.UserId
                };
                await areaRulePlanningTag.Create(_backendConfigurationPnDbContext);
            }
        }

        return planning;
    }

    private async Task UpdateTags(int planningId, TaskWizardCreateModel updateModel, int areaRulePlanningId,
        int? oldItemPlanningTagId, bool updateItemPlanningTags = true)
    {
        var tagsQuery = _backendConfigurationPnDbContext.AreaRulePlanningTags
            .Where(x => x.AreaRulePlanningId == areaRulePlanningId)
            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
            .AsQueryable();

        var tagsToDelete = await tagsQuery
            .Where(x => !updateModel.TagIds.Distinct().Contains(x.ItemPlanningTagId))
            .ToListAsync();

        var tagsToCreate = updateModel.TagIds.Distinct()
            .Except(tagsQuery
                .Select(tag => tag.ItemPlanningTagId)
                .ToList())
            .Select(tagId => new PlanningsTags
            {
                PlanningTagId = tagId,
                PlanningId = planningId,
                CreatedByUserId = _userService.UserId,
                UpdatedByUserId = _userService.UserId
            })
            .ToList();

        foreach (var tags in tagsToDelete)
        {
            if (updateItemPlanningTags)
            {
                var itemPlanningTag = await _itemsPlanningPnDbContext.PlanningsTags
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.PlanningId == planningId)
                    .Where(x => x.PlanningTagId == tags.ItemPlanningTagId)
                    .FirstOrDefaultAsync();
                if (itemPlanningTag != null)
                {
                    itemPlanningTag.UpdatedByUserId = _userService.UserId;
                    await itemPlanningTag.Delete(_itemsPlanningPnDbContext);
                }
            }

            tags.UpdatedByUserId = _userService.UserId;
            await tags.Delete(_backendConfigurationPnDbContext);
        }

        foreach (var tags in tagsToCreate)
        {
            if (updateItemPlanningTags)
            {
                PlanningsTags planningTagsTags = new()
                {
                    PlanningId = tags.PlanningId,
                    PlanningTagId = tags.PlanningTagId,
                    CreatedByUserId = _userService.UserId,
                    UpdatedByUserId = _userService.UserId
                };
                await planningTagsTags.Create(_itemsPlanningPnDbContext);
            }

            var areaRulePlanningTag = new AreaRulePlanningTag
            {
                AreaRulePlanningId = areaRulePlanningId,
                ItemPlanningTagId = tags.PlanningTagId,
                CreatedByUserId = _userService.UserId,
                UpdatedByUserId = _userService.UserId
            };
            await areaRulePlanningTag.Create(_backendConfigurationPnDbContext);
        }

        if (updateItemPlanningTags)
        {
            if (oldItemPlanningTagId.HasValue && updateModel.ItemPlanningTagId.HasValue)
            {
                var tagForDelete = await _itemsPlanningPnDbContext.PlanningsTags
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.PlanningId == planningId)
                    .Where(x => x.PlanningTagId == oldItemPlanningTagId.Value)
                    .FirstOrDefaultAsync();
                var tagForCreate = new PlanningsTags
                {
                    PlanningTagId = updateModel.ItemPlanningTagId.Value,
                    PlanningId = planningId,
                    CreatedByUserId = _userService.UserId,
                    UpdatedByUserId = _userService.UserId
                };

                if (tagForDelete != null)
                {
                    tagForDelete.UpdatedByUserId = _userService.UserId;
                    await tagForDelete.Delete(_itemsPlanningPnDbContext);
                }

                await tagForCreate.Create(_itemsPlanningPnDbContext);
            }
            else if (!oldItemPlanningTagId.HasValue && updateModel.ItemPlanningTagId.HasValue)
            {
                var tagForCreate = new PlanningsTags
                {
                    PlanningTagId = updateModel.ItemPlanningTagId.Value,
                    PlanningId = planningId,
                    CreatedByUserId = _userService.UserId,
                    UpdatedByUserId = _userService.UserId
                };
                await tagForCreate.Create(_itemsPlanningPnDbContext);
            }
            else if (oldItemPlanningTagId.HasValue && !updateModel.ItemPlanningTagId.HasValue)
            {
                var tagForDelete = await _itemsPlanningPnDbContext.PlanningsTags
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.PlanningId == planningId)
                    .Where(x => x.PlanningTagId == oldItemPlanningTagId.Value)
                    .FirstOrDefaultAsync();
                if (tagForDelete != null)
                {
                    tagForDelete.UpdatedByUserId = _userService.UserId;
                    await tagForDelete.Delete(_itemsPlanningPnDbContext);
                }
            }
            else if (!oldItemPlanningTagId.HasValue && !updateModel.ItemPlanningTagId.HasValue)
            {
                // nothing to do
            }
        }
    }
}