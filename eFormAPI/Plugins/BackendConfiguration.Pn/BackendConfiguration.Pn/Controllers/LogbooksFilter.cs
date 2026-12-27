namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Services.ComplianceLogbooks;

/// <summary>
/// Answers 404 to every action of the logbook controllers while the tenant's logbook switch
/// (<see cref="LogbooksSwitch"/>) is off, on top of <see cref="ComplianceModuleFilter"/>.
/// </summary>
public sealed class LogbooksFilter(BackendConfigurationPnDbContext dbContext) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!await LogbooksSwitch.IsEnabledAsync(dbContext, context.HttpContext.RequestAborted))
        {
            context.Result = new NotFoundResult();
            return;
        }

        await next();
    }
}
