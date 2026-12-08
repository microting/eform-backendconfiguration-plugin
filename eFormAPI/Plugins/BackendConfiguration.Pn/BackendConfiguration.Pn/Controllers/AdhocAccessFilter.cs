namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Services.BackendConfigurationAdhocService.Access;

/// <summary>
/// The "AdhocAccess" gate of spec §6.3 (decision F1: an action filter, not an ASP.NET policy, because roles need
/// database lookups): with <c>AdhocAccessEnforced</c> on, a web user without any Adhoc role (no admin, no
/// <c>adhoc_enable</c>, no Leder site, no property) gets 403 on every route, <c>GET me</c> included. The Angular page
/// shows "Ingen adgang til Adhoc" for it instead of logging out. With enforcement off every web user passes (§7.4).
/// </summary>
public sealed class AdhocAccessFilter(IAdhocActorResolver actors, IAdhocAccessResolver access) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var resolved = await access.ResolveAsync(await actors.ResolveWebAsync());
        if (resolved.Enforced && !resolved.HasAnyRole)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        await next();
    }
}
