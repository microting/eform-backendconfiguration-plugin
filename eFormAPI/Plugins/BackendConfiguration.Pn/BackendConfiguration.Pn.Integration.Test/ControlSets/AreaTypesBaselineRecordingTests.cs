#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Compliance area types, Task 0: what Halebid's and "Områder"'s area writes do today, recorded before any area-type
/// code exists. Every later task must reproduce these files byte for byte. The rows are written through three private
/// records, so a column added later never shows in a dump. A test compares with its file and fails when it is missing
/// (see <see cref="ControlSetsRecording"/>); FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files, then run again
/// without it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AreaTypesBaselineRecordingTests : SharedAreasTestBase
{
    private const string Folder = "AreaTypesBaseline";
    private const LocationModule C = LocationModule.Compliance;
    private const LocationModule T = LocationModule.TailBite;

    private sealed record AreaRow(int Id, int PropertyId, int? ParentId, PropertyLocationKind Kind, string Name,
        int SortOrder, bool HasQr, string WorkflowState);

    private sealed record ModuleRow(int PropertyLocationId, LocationModule Module, string WorkflowState);

    private sealed record AreaVersionRow(int PropertyLocationId, int? ParentId, PropertyLocationKind Kind, string Name,
        int Version);

    /// <summary>The answer of a service call. The created id is a database counter, so it is named by its kind.</summary>
    private sealed record Answer(bool Success, string? Message, int ModelId);

    private static SharedLocationService Service(BackendConfigurationPnDbContext db) =>
        new(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null);

    /// <summary>One request: a context of its own, as a request has.</summary>
    private async Task<TResult> CallAsync<TResult>(Func<SharedLocationService, Task<TResult>> call)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await call(Service(db));
    }

    /// <summary>
    /// One token space for areas: the recorder names an id by its property ("Id", "ParentId", "PropertyLocationId"
    /// each get a space of their own), so a parent would not say which area it is. Here every reference to an area is
    /// "Area#k", k by first appearance (areas are read by id), and a recording pins the parent relation.
    /// </summary>
    private sealed class AreaTokens
    {
        private readonly Dictionary<int, string> _tokens = new();

        public string Of(int id) => _tokens.TryGetValue(id, out var token) ? token : _tokens[id] = $"Area#{_tokens.Count + 1}";

        public JsonNode? Of(int? id) => id is { } value ? Of(value) : null;

        /// <summary>Overwrites the area references of the rows in <paramref name="rows"/> (kept in the order of <paramref name="source"/>).</summary>
        public JsonNode Rewrite<TRow>(JsonNode rows, IReadOnlyList<TRow> source, Func<TRow, (string Key, int? Id)[]> references)
        {
            for (var i = 0; i < source.Count; i++)
            {
                var row = rows.AsArray()[i]!.AsObject();
                foreach (var (key, id) in references(source[i]))
                {
                    row[key] = Of(id);
                }
            }

            return rows;
        }
    }

    /// <summary>The property's areas, their module rows and their version rows, each ordered by id.</summary>
    private async Task<JsonObject> RowsAsync(ControlSetsRecorder recorder, AreaTokens tokens, int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var areas = await db.PropertyLocations.AsNoTracking().Where(x => x.PropertyId == propertyId)
            .OrderBy(x => x.Id).ToListAsync();
        var ids = areas.Select(x => x.Id).ToList();
        var modules = await db.PropertyLocationModules.AsNoTracking().Where(x => ids.Contains(x.PropertyLocationId))
            .OrderBy(x => x.Id).ToListAsync();
        var versions = await db.PropertyLocationVersions.AsNoTracking().Where(x => ids.Contains(x.PropertyLocationId))
            .OrderBy(x => x.Id).ToListAsync();
        // Areas first, in id order, so the numbering follows the ids; a parent always has a lower id than its children
        // in these scenarios, and a later one is numbered when it is first seen.
        foreach (var area in areas) tokens.Of(area.Id);
        var areaRows = areas.Select(x => new AreaRow(x.Id, x.PropertyId, x.ParentId, x.Kind, x.Name, x.SortOrder,
            !string.IsNullOrEmpty(x.QrCode), x.WorkflowState ?? "")).ToList();
        var moduleRows = modules.Select(x => new ModuleRow(x.PropertyLocationId, x.Module, x.WorkflowState ?? "")).ToList();
        var versionRows = versions.Select(x => new AreaVersionRow(x.PropertyLocationId, x.ParentId, x.Kind, x.Name,
            x.Version)).ToList();
        return new JsonObject
        {
            ["AreaRow"] = tokens.Rewrite(recorder.Json(areaRows)!, areaRows,
                x => [("Id", x.Id), ("ParentId", x.ParentId)]),
            ["ModuleRow"] = tokens.Rewrite(recorder.Json(moduleRows)!, moduleRows,
                x => [("PropertyLocationId", x.PropertyLocationId)]),
            ["AreaVersionRow"] = tokens.Rewrite(recorder.Json(versionRows)!, versionRows,
                x => [("PropertyLocationId", x.PropertyLocationId), ("ParentId", x.ParentId)])
        };
    }

    /// <summary>
    /// The new Halebid's own writes: create a stable, a pen range, rename, move to the root, delete. The switches
    /// change nothing, so both states record one file.
    /// </summary>
    [TestCase("off")]
    [TestCase("sharedOnModuleOff")]
    public async Task Record_HalebidAreaWrites(string state)
    {
        await SetSwitchStateAsync(state);
        var property = await SeedPropertyAsync("Staldgården");
        await SeedHalebidPropertyAsync(property);
        await new PropertyWorker
        {
            PropertyId = property, WorkerId = SiteId, TailBiteManager = true, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(BackendConfigurationPnDbContext!);

        var recorder = NewRecorder();
        var tokens = new AreaTokens();
        var steps = new JsonObject();
        async Task StepAsync(string name, Func<TailBiteSetupService, Task> write)
        {
            await using (var db = CreateFreshBackendConfigurationDbContext())
            {
                await write(TailBiteSetup(db));
            }

            steps[name] = await RowsAsync(recorder, tokens, property);
        }

        int root;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            root = (await TailBiteSetup(db).GetTreeAsync(SiteId, property)).Locations.Single(x => x.ParentId == null).Id;
        }

        var stable = 0;
        IReadOnlyList<int> pens = [];
        await StepAsync("1 create Stald A", async x => stable = await x.CreateLocationAsync(SiteId, root, "Stald A"));
        await StepAsync("2 pen range of 3",
            async x => pens = await x.CreatePenRangeAsync(SiteId, stable, "Sti ", 1, 3));
        await StepAsync("3 rename a pen", x => x.RenameLocationAsync(SiteId, pens[0], "Sti 1 omdøbt"));
        await StepAsync("4 move a pen to the root", x => x.MoveLocationAsync(SiteId, pens[1], root));
        await StepAsync("5 delete a pen", x => x.DeleteLocationAsync(SiteId, pens[2]));

        await RecordAsync(steps, "HalebidAreaWrites");
    }

    /// <summary>
    /// "Områder"'s writes with the module on, without area types: create a stable at the top and a room under it, the
    /// same-name link with both modules, rename, set modules and delete.
    /// </summary>
    [Test]
    public async Task Record_AreasEditorWithoutTypes()
    {
        // The module is on and the shared-areas setting has no row, as in SharedLocationServiceTests.
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
        var property = await SeedPropertyAsync("Områdegården");
        await SeedHalebidPropertyAsync(property);

        var recorder = NewRecorder();
        var tokens = new AreaTokens();
        var steps = new JsonObject();
        async Task<int> StepAsync(string name, Func<SharedLocationService, Task<(bool, string?, int)>> call)
        {
            var (success, message, modelId) = await CallAsync(call);
            var rows = await RowsAsync(recorder, tokens, property);
            var result = recorder.Json(new Answer(success, message, modelId))!.AsObject();
            // The created id is an area of the rows above: it gets that area's token (0 when nothing was created).
            if (modelId != 0) result["ModelId"] = tokens.Of(modelId);
            steps[name] = new JsonObject { ["Result"] = result, ["Rows"] = rows };
            return modelId;
        }

        static async Task<(bool, string?, int)> Data(Task<OperationDataResult<int>> call)
        {
            var result = await call;
            return (result.Success, result.Message, result.Model);
        }

        static async Task<(bool, string?, int)> Plain(Task<OperationResult> call)
        {
            var result = await call;
            return (result.Success, result.Message, 0);
        }

        var stable = await StepAsync("1 create Stald 1 at the top", x => Data(x.CreateAsync(property,
            new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald 1" })));
        var room = await StepAsync("2 create Rum A under it", x => Data(x.CreateAsync(property,
            new SharedLocationCreateModel { ParentId = stable, Kind = PropertyLocationKind.Room, Name = "Rum A" })));
        await StepAsync("3 same-name link with Compliance and TailBite", x => Data(x.CreateAsync(property,
            new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "stald 1 ", Modules = [C, T] })));
        await StepAsync("4 rename Rum A", x => Plain(x.UpdateAsync(room,
            new PropertyLocationUpdateModel { ParentId = stable, Name = "Rum B", SortOrder = 1 })));
        await StepAsync("5 set modules of Rum B", x => Plain(x.SetModulesAsync(room,
            new SharedLocationModulesModel { Modules = [C, T] })));
        await StepAsync("6 delete Rum B", x => Plain(x.DeleteAsync(room, false)));

        await RecordAsync(steps, "AreasEditorWithoutTypes");
    }

    private static Task RecordAsync(JsonNode steps, string name) =>
        ControlSetsRecording.AssertAsync(steps, Folder, name);
}
