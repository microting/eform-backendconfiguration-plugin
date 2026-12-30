// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

public class TailBiteOutbreakNotifier(BackendConfigurationPnDbContext db, ITailBitePushSender push) : ITailBiteOutbreakNotifier
{
    internal const string OpenedTitle = "Udbrud af halebid";

    public async Task NotifyOpenedAsync(int propertyId, IReadOnlyList<OutbreakOutcome> outcomes)
    {
        var openedIds = outcomes.Where(o => o.Opened).Select(o => o.OutbreakId).ToList();
        if (openedIds.Count == 0) return;

        var managers = await db.PropertyWorkers
            .Where(pw => pw.PropertyId == propertyId && pw.TailBiteManager && pw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(pw => pw.WorkerId).Distinct().ToListAsync();
        // The join intentionally includes removed locations: an outbreak opened on a since-removed location still notifies.
        var opened = await db.TailBiteOutbreaks.Where(o => openedIds.Contains(o.Id))
            .Join(TailBiteAreas.Query(db), o => o.PropertyLocationId, l => l.Id, (o, l) => new { o.Id, l.Name }).ToListAsync();

        foreach (var outbreak in opened)
        {
            var data = new Dictionary<string, string> { ["type"] = "tailbite_outbreak", ["outbreak_id"] = outbreak.Id.ToString() };
            var body = $"{outbreak.Name}: risikovurdering mangler.";
            foreach (var site in managers)
                await push.SendToSiteAsync(site, OpenedTitle, body, data,
                    new NotificationDispatchSubject(NotificationDispatchKind.TailBiteOutbreak, NotificationSender.PluginHost,
                        DeviceAppIds.Halebid, site, PropertyId: propertyId),
                    NotificationDispatchSubjectType.TailBiteOutbreak, outbreak.Id);
        }
    }
}
