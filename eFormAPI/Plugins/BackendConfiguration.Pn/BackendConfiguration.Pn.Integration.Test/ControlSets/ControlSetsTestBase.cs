namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.RegularExpressions;
using System.Threading;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.BackendConfigurationWorkerTagsService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using SdkCore = eFormCore.Core;
using SdkFolder = Microting.eForm.Infrastructure.Data.Entities.Folder;

/// <summary>
/// The tenant of every part 3 fixture: part 1's (<see cref="FieldFrequencyTestBase"/>: one property, one worker,
/// Danish, UTC) plus the services of the compliance module's third part as later tasks add them and the seeding
/// helpers they share. A fixture of part 3 lives in this namespace, which also keeps the new-table guard quiet
/// about it. Nothing here replaces a service of part 1.
/// </summary>
public abstract class ControlSetsTestBase : FieldFrequencyTestBase
{
    // The catch-up's in-flight guard is static and keyed on the property id, and fixtures run in parallel: ids that
    // start at 1 in every database would block each other. Part 1 starts at 710000.
    private static int _nextUniqueId = 720000;
    private static readonly Regex TableName = new("^[A-Za-z]+$", RegexOptions.Compiled);

    private SdkCore? _sdkCore;

    /// <summary>Registers the part 3 services and the part 1 services that part 1's fixtures never needed.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        services.AddScoped(_ => CreateFreshTimePlanningDbContext());
        services.AddTransient<IBackendConfigurationCompliancesService, BackendConfigurationCompliancesService>();
        services.AddTransient<IBackendConfigurationWorkerTagsService, BackendConfigurationWorkerTagsService>();
        services.AddTransient<Services.ComplianceLocations.IComplianceLocationService,
            Services.ComplianceLocations.ComplianceLocationService>();
        // p3s6: the planning's close as the shared places' CloseLinksAtLocation, as the plugin registers it, with the
        // rollout create it needs for "Opret igen". A fixture may replace the wizard creator after this.
        services.AddTransient<Services.ComplianceRollouts.ITaskWizardCoreCreator>(sp =>
            (Services.BackendConfigurationTaskWizardService.BackendConfigurationTaskWizardService)sp
                .GetRequiredService<Services.BackendConfigurationTaskWizardService.IBackendConfigurationTaskWizardService>());
        services.AddTransient<Services.ComplianceRollouts.IControlTaskUpdateModelSource>(sp =>
            (Services.BackendConfigurationTaskListService.BackendConfigurationTaskListService)sp
                .GetRequiredService<Services.BackendConfigurationTaskListService.IBackendConfigurationTaskListService>());
        Services.ComplianceRollouts.ComplianceRolloutRegistrations.Add(services);
        Services.CompliancePlanning.CompliancePlanningRegistrations.Add(services);
    }

    /// <summary>An items planning context of its own, as a request has (no tracked rows).</summary>
    protected ItemsPlanningPnDbContext CreateFreshItemsPlanningDbContext() =>
        new(new DbContextOptionsBuilder<ItemsPlanningPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-angular-items-planning-plugin"),
                new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure()).Options);

    protected async Task<SdkCore> SdkAsync() => _sdkCore ??= await GetCore();

    /// <summary>Switches the compliance module on: the live <c>PluginConfigurationValues</c> row reads "true".</summary>
    protected async Task SwitchOnAsync() => await WriteSwitchAsync("true");

    protected async Task SwitchOffAsync() => await WriteSwitchAsync("false");

    private async Task WriteSwitchAsync(string value)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        object[] parameters = [ComplianceModuleSwitch.SettingName, DateTime.UtcNow, Constants.WorkflowStates.Created, value];
        await db.Database.ExecuteSqlRawAsync(
            @"INSERT INTO `PluginConfigurationValues`
                  (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`, `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
              SELECT {0}, {3}, {1}, {1}, 1, {2}, 0, 0 FROM DUAL
              WHERE NOT EXISTS (SELECT 1 FROM `PluginConfigurationValues` `existing` WHERE `existing`.`Name` = {0})",
            parameters);
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE `PluginConfigurationValues` SET `Value` = {3}, `WorkflowState` = {2}, `UpdatedAt` = {1} WHERE `Name` = {0}",
            parameters);
    }

    /// <summary>
    /// A property with its tag, its "00. Logbøger" folder and area link, and the tenant's worker as a live member, as
    /// the one of <see cref="FieldFrequencyTestBase"/> plus the folder a task is created in. The folder id is
    /// <see cref="FolderOf"/>.
    /// </summary>
    protected async Task<int> SeedPropertyAsync(string name)
    {
        var sdk = await SdkAsync();
        await using var sdkDb = sdk.DbContextHelper.GetDbContext();
        var danish = await sdkDb.Languages.FirstAsync(x => x.LanguageCode == "da");

        var folder = new SdkFolder { MicrotingUid = Interlocked.Increment(ref _nextUniqueId) };
        await folder.Create(sdkDb);
        await new FolderTranslation { FolderId = folder.Id, LanguageId = danish.Id, Name = "00. Logbøger" }.Create(sdkDb);

        var tag = new PlanningTag { Name = name, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await tag.Create(ItemsPlanningPnDbContext!);

        var bc = BackendConfigurationPnDbContext!;
        var property = new BcProperty
        {
            Id = Interlocked.Increment(ref _nextUniqueId), Name = name, ItemPlanningTagId = tag.Id,
            FolderId = folder.Id, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await property.Create(bc);
        await new PropertyWorker { PropertyId = property.Id, WorkerId = SiteId, CreatedByUserId = 1, UpdatedByUserId = 1 }
            .Create(bc);

        var logbooks = await bc.AreaTranslations.Where(x => x.Name == "01. Log books")
            .Select(x => x.AreaId).FirstAsync();
        var areaProperty = new AreaProperty
        {
            PropertyId = property.Id, AreaId = logbooks, Checked = true, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await areaProperty.Create(bc);
        await new ProperyAreaFolder
        {
            ProperyAreaAsignmentId = areaProperty.Id, FolderId = folder.Id, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);

        Names.Id("property", property.Id, name);
        Names.Id("tag", tag.Id, name);
        _folders[property.Id] = folder.Id;
        return property.Id;
    }

    private readonly Dictionary<int, int> _folders = new();

    /// <summary>The "00. Logbøger" folder of a property made by <see cref="SeedPropertyAsync"/>.</summary>
    protected int FolderOf(int propertyId) => _folders[propertyId];

    /// <summary>A second worker: a site linked to the property, as the tenant's own.</summary>
    protected async Task<int> SeedSiteAsync(string name, int propertyId)
    {
        var sdk = await SdkAsync();
        await using var sdkDb = sdk.DbContextHelper.GetDbContext();
        var danish = await sdkDb.Languages.FirstAsync(x => x.LanguageCode == "da");
        var site = new Site { Name = name, MicrotingUid = Interlocked.Increment(ref _nextUniqueId), LanguageId = danish.Id };
        await site.Create(sdkDb);
        await new PropertyWorker { PropertyId = propertyId, WorkerId = site.Id, CreatedByUserId = 1, UpdatedByUserId = 1 }
            .Create(BackendConfigurationPnDbContext!);
        Names.Id("site", site.Id, name);
        return site.Id;
    }

    /// <summary>A worker group (SDK tag) with live members: the sites are linked to the property as well.</summary>
    protected async Task<int> SeedWorkerTagAsync(string name, int propertyId, params int[] memberSiteIds)
    {
        var sdk = await SdkAsync();
        await using var sdkDb = sdk.DbContextHelper.GetDbContext();
        var tag = new Tag { Name = name };
        await tag.Create(sdkDb);
        var bc = BackendConfigurationPnDbContext!;
        foreach (var siteId in memberSiteIds)
        {
            await new SiteTag { SiteId = siteId, TagId = tag.Id }.Create(sdkDb);
            var linked = await bc.PropertyWorkers.AnyAsync(x => x.PropertyId == propertyId && x.WorkerId == siteId
                && x.WorkflowState != Constants.WorkflowStates.Removed);
            if (!linked)
            {
                await new PropertyWorker { PropertyId = propertyId, WorkerId = siteId, CreatedByUserId = 1, UpdatedByUserId = 1 }
                    .Create(bc);
            }
        }

        Names.Id("tag", tag.Id, name);
        return tag.Id;
    }

    /// <summary>
    /// A form with one text field per entry, each with its frequency (null unit = every round). Until part 2's
    /// IComplianceFormWriter is merged into this branch the rows are written straight to the SDK.
    /// </summary>
    protected async Task<int> SeedTemplateAsync(
        string key, params (string Label, FieldFrequencyUnit? Unit, int? Every)[] fields)
    {
        var form = await CreateFormAsync(key, fields.Select(x => x.Label).ToArray());
        var sdk = await SdkAsync();
        await using var sdkDb = sdk.DbContextHelper.GetDbContext();
        foreach (var (label, unit, every) in fields)
        {
            var id = await (from f in sdkDb.Fields
                            join t in sdkDb.FieldTranslations on f.Id equals t.FieldId
                            where f.CheckListId == form || sdkDb.CheckLists.Any(c => c.Id == f.CheckListId && c.ParentId == form)
                            where t.Text == label
                            select f.Id).FirstAsync();
            await sdkDb.Fields.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
                .SetProperty(f => f.FrequencyUnit, unit).SetProperty(f => f.FrequencyEvery, every));
        }

        return form;
    }

    /// <summary>A form named <paramref name="name"/> with one optional text field per label.</summary>
    protected async Task<int> CreateFormAsync(string name, params string[] labels)
    {
        var items = string.Concat(labels.Select((label, i) => $"""
            <DataItem type='Text'>
              <Id>{i + 1}</Id><Label>{label}</Label><Description><![CDATA[Hjælp til {label}]]></Description>
              <DisplayOrder>{i + 1}</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
              <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color>
            </DataItem>
            """));
        var xml = $"""
            <?xml version='1.0' encoding='UTF-8'?>
            <Main>
              <Id>1</Id><Repeated>0</Repeated><Label>{name}</Label>
              <StartDate>2017-07-07</StartDate><EndDate>2117-07-07</EndDate><Language>da</Language>
              <MultiApproval>false</MultiApproval><FastNavigation>false</FastNavigation>
              <Review>false</Review><Summary>false</Summary><DisplayOrder>0</DisplayOrder>
              <ElementList><Element type='DataElement'>
                <Id>1</Id><Label>{name}</Label><Description><![CDATA[Udfyldes på stedet]]></Description>
                <DisplayOrder>0</DisplayOrder><ReviewEnabled>false</ReviewEnabled><ManualSync>false</ManualSync>
                <ExtraFieldsEnabled>false</ExtraFieldsEnabled><DoneButtonDisabled>false</DoneButtonDisabled>
                <ApprovalEnabled>false</ApprovalEnabled>
                <DataItemList>{items}</DataItemList>
              </Element></ElementList>
            </Main>
            """;
        var core = await SdkAsync();
        var id = await core.TemplateCreate(await core.TemplateFromXml(xml));
        Names.Id("form", id, name);
        return id;
    }

    /// <summary>The number of rows in a part 3 table (the table must exist).</summary>
    protected async Task<int> CountRowsAsync(string table)
    {
        Assert.That(TableName.IsMatch(table), Is.True, $"not a table name: {table}");
        await using var db = CreateFreshBackendConfigurationDbContext();
#pragma warning disable EF1002 // the name is checked above
        return await db.Database.SqlQueryRaw<int>($"SELECT CAST(COUNT(*) AS SIGNED) AS `Value` FROM `{table}`")
            .SingleAsync();
#pragma warning restore EF1002
    }
}
