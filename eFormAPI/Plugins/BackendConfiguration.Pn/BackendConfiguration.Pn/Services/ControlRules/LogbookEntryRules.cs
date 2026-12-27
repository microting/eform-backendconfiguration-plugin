#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <inheritdoc />
/// <remarks>
/// A thin seam over the two internal entry methods, so <see cref="IControlRuleRunner"/> and
/// <see cref="IControlRuleConsequences"/> (and the test fakes that implement them) stay as they are.
/// </remarks>
public sealed class LogbookEntryRules(
    BackendConfigurationPnDbContext dbContext,
    ControlRuleRunner runner,
    ControlRuleConsequences consequences,
    ILogger<LogbookEntryRules> logger) : ILogbookEntryRules
{
    public async Task ProcessSubmittedAsync(int logbookEntryId, CancellationToken ct = default)
    {
        try
        {
            var entry = await dbContext.LogbookEntries.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == logbookEntryId, ct).ConfigureAwait(false);
            if (entry == null)
            {
                return;
            }

            await runner.RunEntryAsync(entry, ct).ConfigureAwait(false);
            // Also when this run added nothing, so a repeat finishes what a crash left.
            await consequences.FinishEntryAsync(logbookEntryId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "The rules of logbook entry {LogbookEntryId} could not be processed", logbookEntryId);
        }
    }
}
