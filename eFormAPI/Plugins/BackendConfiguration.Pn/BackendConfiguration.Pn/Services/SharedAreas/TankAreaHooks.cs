#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Sentry;
using TailBite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The tank screen's hooks into the shared areas (6c, spec §6), called by the area-rule service after its own write
/// has saved. While the shared-areas switch is off each one reads the settings and does nothing else; inside
/// <see cref="TankAreas.Silence"/> (a write "Områder" started) they do nothing at all. A hook that fails is reported and
/// leaves the tank screen's answer alone: the switch's next run links what is missing.
/// The tank screen is open to every signed-in user, while shared areas are written by admins only ("Områder"). So for
/// a caller who is not an admin the hooks never create, rename or delete an area: a new tank stays unlinked (the next
/// switch-on, or an admin's next tank create on the property, links it), a rename reaches the workers but leaves the area's name, and a delete removes the
/// link only. The tank write itself is the same for every caller.
/// </summary>
public static class TankAreaHooks
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>After a create on a property area: a new tank gets its area and link.</summary>
    public static Task AfterCreateAsync(BackendConfigurationPnDbContext db, int propertyAreaId, bool callerIsAdmin) =>
        GuardedAsync(db, async () =>
        {
            if (!callerIsAdmin)
            {
                return;
            }

            var propertyArea = await db.AreaProperties.AsNoTracking()
                .Where(x => x.Id == propertyAreaId && x.Area.Type == AreaTypesEnum.Type2)
                .Select(x => new { x.PropertyId })
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (propertyArea is not null)
            {
                await Writer(db).RunAsync(propertyArea.PropertyId,
                    () => TankAreas.LinkAsync(db, propertyArea.PropertyId)).ConfigureAwait(false);
            }
        });

    /// <summary>The tank's live names by language, before an update (<see cref="AfterUpdateAsync"/> compares them).</summary>
    public static async Task<Dictionary<int, string>> NamesAsync(BackendConfigurationPnDbContext db, int ruleId) =>
        (await db.AreaRuleTranslations.AsNoTracking()
            .Where(x => x.AreaRuleId == ruleId && x.WorkflowState != Removed)
            .Select(x => new { x.LanguageId, x.Name })
            .ToListAsync().ConfigureAwait(false))
        .GroupBy(x => x.LanguageId).ToDictionary(g => g.Key, g => g.First().Name);

    /// <summary>
    /// After an update that changed a linked tank's names: the area takes the tank's name, then the existing planning
    /// is renamed for the workers (<see cref="TankWorkerRename"/>).
    /// </summary>
    public static Task AfterUpdateAsync(BackendConfigurationPnDbContext db, eFormCore.Core core,
        ItemsPlanningPnDbContext itemsPlanning, int ruleId, IReadOnlyDictionary<int, string> namesBefore, int userId,
        bool callerIsAdmin, IBackendConfigurationLocalizationService? localization) =>
        GuardedAsync(db, async () =>
        {
            var namesAfter = await NamesAsync(db, ruleId).ConfigureAwait(false);
            if (namesAfter.Count == namesBefore.Count
                && namesAfter.All(x => namesBefore.TryGetValue(x.Key, out var before) && before == x.Value))
            {
                return;
            }

            var area = await TankAreas.AreaOfAsync(db, ruleId).ConfigureAwait(false);
            if (area is null)
            {
                return;
            }

            if (callerIsAdmin)
            {
                await Writer(db).RunAsync(area.PropertyId, () => TankAreas.RenameAreaAsync(db, ruleId))
                    .ConfigureAwait(false);
            }

            await TankWorkerRename.RunAsync(core, db, itemsPlanning, ruleId, userId, localization)
                .ConfigureAwait(false);
        });

    /// <summary>After a tank was deleted: it leaves its area, which stays if another module uses it.</summary>
    public static Task AfterDeleteAsync(BackendConfigurationPnDbContext db, int ruleId, int propertyId,
        bool callerIsAdmin) =>
        GuardedAsync(db, () => Writer(db).RunAsync(propertyId,
            () => callerIsAdmin ? TankAreas.UnlinkAsync(db, ruleId) : TankAreas.RemoveLinksAsync(db, ruleId)));

    private static async Task GuardedAsync(BackendConfigurationPnDbContext db, Func<Task> hook)
    {
        if (TankAreas.Silenced || !await SharedAreasSwitch.IsEnabledAsync(db).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            await hook().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Console.WriteLine($"6c tank hook failed: {e}");
            SentrySdk.CaptureException(e);
        }
    }

    private static SharedAreaWriter Writer(BackendConfigurationPnDbContext db) =>
        new(db, new TailBitePropertyLock(db));
}
