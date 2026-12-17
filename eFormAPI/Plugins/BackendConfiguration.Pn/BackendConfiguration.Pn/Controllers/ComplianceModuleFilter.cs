namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Services.ComplianceModule;

/// <summary>
/// Answers 404 to every action of the compliance module while the module is off for this tenant, so a tenant that
/// never turned it on cannot reach anything new, not even by URL. Applied as
/// <c>[ServiceFilter(typeof(ComplianceModuleFilter))]</c> on every compliance-module controller except the status one.
/// </summary>
public sealed class ComplianceModuleFilter(BackendConfigurationPnDbContext dbContext) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, context.HttpContext.RequestAborted))
        {
            context.Result = new NotFoundResult();
            return;
        }

        await next();
    }
}
