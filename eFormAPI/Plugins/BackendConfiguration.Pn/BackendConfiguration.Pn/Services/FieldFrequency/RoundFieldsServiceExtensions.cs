using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

#nullable enable

public static class RoundFieldsServiceExtensions
{
    /// <summary>The task's form: from its loaded area rule, else read.</summary>
    internal static async Task<int?> FormIdOfAsync(this BackendConfigurationPnDbContext dbContext,
        AreaRulePlanning arp) =>
        arp.AreaRule?.EformId ?? await dbContext.AreaRules.AsNoTracking()
            .Where(x => x.Id == arp.AreaRuleId).Select(x => x.EformId).FirstOrDefaultAsync()
            .ConfigureAwait(false);

    /// <summary>
    /// <see cref="IRoundFieldsService.RecalculateOpenRounds"/> after a round was deleted, the series moved or the
    /// task resumed. It never stops the user's action: an error goes to <paramref name="logError"/> and the open
    /// rounds keep the fields they have. A task with compliance off is not looked at.
    /// </summary>
    public static async Task RecalculateOpenRoundsSafely(this IRoundFieldsService? service,
        BackendConfigurationPnDbContext dbContext, AreaRulePlanning arp, Action<Exception> logError)
    {
        if (service == null || !arp.ComplianceEnabled) return;
        try
        {
            var formId = await dbContext.FormIdOfAsync(arp).ConfigureAwait(false);
            if (formId is > 0)
            {
                await service.RecalculateOpenRounds(arp, formId.Value).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logError(e);
        }
    }
}
