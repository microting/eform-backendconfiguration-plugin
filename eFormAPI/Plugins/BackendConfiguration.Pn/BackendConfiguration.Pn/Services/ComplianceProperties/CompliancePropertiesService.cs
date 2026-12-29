#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceProperties;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComplianceTemplates;
using Infrastructure.Helpers;
using Infrastructure.Models.ComplianceProperties;
using Infrastructure.Models.Properties;
using Infrastructure.Models.Settings;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using SharedAreas;
using BackendConfigurationLocalizationService;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7). Create and Update go through the same helpers as the old page (folders,
/// entity groups, PlanningTag, eForm names), with <see cref="PropertySaveOptions"/> for what the new page adds: the
/// structured address, Ejer and Source, written on the row in the same save, and the PlanningTag name. An empty Navn saves the address line as the name
/// (EJD-name C), so every reader shows the address; a stored name is never rewritten otherwise. The rules are
/// <see cref="PropertyValidator"/>'s.
/// </summary>
public sealed partial class CompliancePropertiesService(
    BackendConfigurationPnDbContext db,
    ItemsPlanningPnDbContext itemsPlanningDb,
    IEFormCoreService coreHelper,
    IUserService userService,
    IPluginDbOptions<BackendConfigurationBaseSettings> settings,
    IBackendConfigurationLocalizationService localization,
    ICvrLookup cvrLookup)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Stamped on every property this page makes (E5: shown once import lands).</summary>
    public const string ManualSource = "manual";

    private const int MaxTypeColours = 5;

    private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex ZipCodePattern();

    public async Task<OperationDataResult<PropertyOverviewModel>> IndexAsync(PropertyOverviewRequest request,
        CancellationToken ct = default)
    {
        var properties = await db.Properties.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new PropertyOverviewRow
            {
                Id = x.Id, Name = x.Name, Address = x.Address, Street = x.Street, ZipCode = x.ZipCode, City = x.City,
                Chr = x.CHR, Cvr = x.CVR, OwnerName = x.OwnerName
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var areas = (await CountedAreas(db).ToListAsync(ct).ConfigureAwait(false))
            .OrderBy(x => x.TypeSortOrder).ThenBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToLookup(x => x.PropertyId);
        foreach (var row in properties)
        {
            var own = areas[row.Id].ToList();
            row.OpenTypedAreaCount = own.Count;
            row.TypeColours = own.Take(MaxTypeColours).Select(x => x.Colour).ToList();
        }

        var zipCodes = properties.Where(x => !string.IsNullOrWhiteSpace(x.ZipCode))
            .GroupBy(x => x.ZipCode!.Trim())
            .Select(g => new PropertyZipCodeModel
            {
                Zip = g.Key,
                Count = g.Count(),
                City = g.Where(x => !string.IsNullOrWhiteSpace(x.City)).GroupBy(x => x.City!.Trim())
                    .OrderByDescending(c => c.Count()).ThenBy(c => c.Key, StringComparer.Create(Danish, true))
                    .Select(c => c.Key).FirstOrDefault()
            })
            .OrderBy(x => x.Zip, StringComparer.Ordinal)
            .ToList();

        var zip = request.Zip?.Trim();
        var search = request.Search?.Trim();
        var shown = properties
            .Where(x => string.IsNullOrEmpty(zip) || x.ZipCode?.Trim() == zip)
            .Where(x => string.IsNullOrEmpty(search) || Matches(x, search))
            .OrderBy(x => x.Name, StringComparer.Create(Danish, true)).ThenBy(x => x.Id)
            .ToList();

        return new OperationDataResult<PropertyOverviewModel>(true, new PropertyOverviewModel
        {
            Total = properties.Count, ZipCodes = zipCodes, Items = shown
        });
    }

    public async Task<OperationDataResult<PropertySaveResultModel>> CreateAsync(PropertySaveModel model,
        CancellationToken ct = default)
    {
        var input = Input.From(model);
        await ValidateAsync(input, current: null, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await BackendConfigurationPropertiesServiceHelper.Create(new PropertyCreateModel
            {
                Name = input.EffectiveName,
                Address = input.Address,
                Chr = input.Chr!,
                Cvr = input.Cvr!,
                LanguagesIds = model.LanguageIds.Distinct().ToList(),
                // As the old dialog sends them when left alone.
                MainMailAddress = ""
            }, core, userService.UserId, db, itemsPlanningDb, settings.Value.MaxChrNumbers,
            settings.Value.MaxCvrNumbers, new PropertySaveOptions
            {
                PlanningTagName = PlanningTagName(input.EffectiveName, input.Address),
                Configure = property =>
                {
                    input.WriteTo(property);
                    property.Source = ManualSource;
                }
            }).ConfigureAwait(false);

        if (!result.Success)
        {
            throw ComplianceRequestException.BadRequest(result.Message);
        }

        return new OperationDataResult<PropertySaveResultModel>(true,
            localization.GetString("SuccessfullyCreatingProperties"), new PropertySaveResultModel { Id = result.Model });
    }

    public async Task<OperationResult> UpdateAsync(int id, PropertySaveModel model, CancellationToken ct = default)
    {
        var current = await db.Properties.AsNoTracking().Include(x => x.SelectedLanguages)
            .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
            ?? throw ComplianceRequestException.NotFound(CompliancePropertyErrors.NotFound);
        var input = Input.From(model);
        await ValidateAsync(input, current, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await BackendConfigurationPropertiesServiceHelper.Update(new PropertiesUpdateModel
            {
                Id = id,
                Name = input.EffectiveName,
                Address = input.Address,
                Chr = input.Chr!,
                Cvr = input.Cvr!,
                // Everything the dialog does not show stays as it is: the helper would otherwise drop the languages,
                // switch work orders or clear the mail address.
                LanguagesIds = current.SelectedLanguages.Select(x => x.LanguageId).ToList(),
                WorkorderEnable = current.WorkorderEnable,
                MainMailAddress = current.MainMailAddress,
                TailBiteEnabled = null
            }, core, userService, db, itemsPlanningDb, localization, new PropertySaveOptions
            {
                PlanningTagName = PlanningTagName(input.EffectiveName, input.Address),
                Configure = input.WriteTo
            }).ConfigureAwait(false);

        if (!result.Success)
        {
            throw ComplianceRequestException.BadRequest(result.Message);
        }

        return new OperationResult(true, localization.GetString("SuccessfullyUpdateProperties"));
    }

    public async Task<OperationDataResult<CvrLookupResultModel>> CvrLookupAsync(string? cvr,
        CancellationToken ct = default) =>
        new(true, new CvrLookupResultModel
        {
            OwnerName = cvr == null ? null : await cvrLookup.OwnerNameAsync(cvr.Trim(), ct).ConfigureAwait(false)
        });

    /// <summary>"‹vej og nr.›, ‹postnr.› ‹by›": the legacy Address every old reader keeps using.</summary>
    public static string AddressLine(string street, string zipCode, string city) => $"{street}, {zipCode} {city}";

    /// <summary>EJ-4: "0. ‹Name›" when the name is the address, else the old "0. ‹Name› - ‹Address›".</summary>
    public static string PlanningTagName(string name, string address) =>
        string.Equals(name, address, StringComparison.Ordinal) ? $"0. {name}" : $"0. {name} - {address}";

    private async Task ValidateAsync(Input input, Property? current, CancellationToken ct)
    {
        var errors = new List<string>();
        if (input.Street == null)
        {
            errors.Add(CompliancePropertyErrors.StreetRequired);
        }

        if (input.ZipCode == null || !ZipCodePattern().IsMatch(input.ZipCode))
        {
            errors.Add(CompliancePropertyErrors.ZipCodeInvalid);
        }

        if (input.City == null)
        {
            errors.Add(CompliancePropertyErrors.CityRequired);
        }

        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        var refusal = await PropertyValidator.ValidateAsync(db, input.EffectiveName, input.Chr, input.Cvr, current,
            settings.Value.MaxChrNumbers, settings.Value.MaxCvrNumbers, ct).ConfigureAwait(false);
        if (refusal != null)
        {
            throw ComplianceRequestException.BadRequest(refusal);
        }
    }

    /// <summary>
    /// The areas Opsætning (R5, E7) counts, per property: live and open on a live property, with a live and open type,
    /// not the property root, and at the top (no parent, or a parent that is the root or not live and open). The
    /// overview orders them by the type's and then the area's sort order. "Klar til drift" (N5) reads the same rows,
    /// so its "Stalde og områder" item and the Områder column can never disagree.
    /// </summary>
    internal static IQueryable<CountedArea> CountedAreas(BackendConfigurationPnDbContext db)
    {
        var open = SharedAreaStore.LiveAndOpen(db);
        return open
            .Where(x => x.AreaTypeId != null && x.Kind != PropertyLocationKind.PropertyRoot)
            .Where(x => x.ParentId == null
                        || !open.Any(p => p.Id == x.ParentId && p.Kind != PropertyLocationKind.PropertyRoot))
            .Join(db.AreaTypes.Where(t => t.WorkflowState != Removed && t.ClosedAt == null), x => x.AreaTypeId,
                t => t.Id, (x, t) => new CountedArea
                {
                    PropertyId = x.PropertyId, Id = x.Id, SortOrder = x.SortOrder, TypeSortOrder = t.SortOrder,
                    Colour = t.Color
                })
            .AsNoTracking();
    }

    /// <summary>A member-initialised class, not a positional record: EF composes filters over it.</summary>
    internal sealed class CountedArea
    {
        public int PropertyId { get; init; }
        public int Id { get; init; }
        public int SortOrder { get; init; }
        public int TypeSortOrder { get; init; }
        public string? Colour { get; init; }
    }

    private static bool Matches(PropertyOverviewRow row, string search) =>
        new[] { row.Name, row.Address, row.Chr, row.Cvr, row.OwnerName }
            .Any(x => x != null && x.Contains(search, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>The dialog's fields, trimmed; an empty one is null.</summary>
    private sealed record Input(string? Street, string? ZipCode, string? City, string? Name, string? Chr, string? Cvr,
        string? OwnerName)
    {
        public static Input From(PropertySaveModel model) => new(
            PropertyValidator.Normalise(model.Street), PropertyValidator.Normalise(model.ZipCode),
            PropertyValidator.Normalise(model.City), PropertyValidator.Normalise(model.Name),
            PropertyValidator.Normalise(model.Chr), PropertyValidator.Normalise(model.Cvr),
            PropertyValidator.Normalise(model.OwnerName));

        public string Address => AddressLine(Street!, ZipCode!, City!);

        /// <summary>EJD-name C: an empty Navn makes the address the property's name.</summary>
        public string EffectiveName => Name ?? Address;

        public void WriteTo(Property property)
        {
            property.Street = Street;
            property.ZipCode = ZipCode;
            property.City = City;
            property.OwnerName = OwnerName;
        }
    }
}
