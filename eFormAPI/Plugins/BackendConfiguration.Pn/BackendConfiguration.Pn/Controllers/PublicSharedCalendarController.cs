#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceSharedCalendar;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Sentry;
using Services.ComplianceSharedCalendar;
using Services.ComplianceTemplates;

/// <summary>
/// The one anonymous action of the shared calendar (spec section 5): anyone with a live code, sent in the
/// <see cref="CodeHeader"/> header and never in the URL, reads that property's calendar. The checks run in the spec's
/// order: switch (<see cref="ComplianceModuleFilter"/>, 404), brake (429), code (404 with no query), dates (400),
/// lookup (404), cache, reader and the answer's language (500 when either fails). Unknown, withdrawn, expired and deleted-property codes answer the
/// same empty 404. Every answer is <c>Cache-Control: no-store</c> and every error has an empty body.
/// <para>The code is never logged. It is taken off the request before the switch filter runs, so neither a log nor
/// a Sentry event of the request (the host attaches the request's headers to its events) can carry it.</para>
/// </summary>
[AllowAnonymous]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/public/shared-calendar")]
public class PublicSharedCalendarController(
    SharedCalendarBrake brake,
    SharedCalendarCache cache,
    SharedCalendarService links,
    SharedCalendarReader reader,
    IEFormCoreService coreHelper,
    ILogger<PublicSharedCalendarController> logger) : Controller
{
    internal const string CodeHeader = "X-Calendar-Code";

    /// <summary>
    /// Runs before every other action filter (a controller's own filter is ordered first), after model binding has
    /// read the code into the action's argument.
    /// </summary>
    [NonAction]
    public override Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        Response.Headers.CacheControl = "no-store";
        Request.Headers.Remove(CodeHeader);
        return next();
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromHeader(Name = CodeHeader)] string? code, [FromQuery] string? from,
        [FromQuery] string? to)
    {
        if (!brake.TryEnter(HttpContext))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        if (!SharedCalendarService.IsWellFormedCode(code))
        {
            return NotFound();
        }

        var today = links.Today();
        if (SharedCalendarRange.Check(from, to, today, out var fromDate, out var toDate) != null)
        {
            return BadRequest();
        }

        var ct = HttpContext.RequestAborted;
        var link = await links.FindLiveLinkAsync(code!, today, ct).ConfigureAwait(false);
        if (link == null)
        {
            return NotFound();
        }

        SharedCalendarModel answer;
        bool danish;
        try
        {
            answer = await cache.GetOrReadAsync(link.PropertyId, link.LanguageId, fromDate, toDate,
                () => reader.ReadAsync(link.PropertyId, fromDate, toDate, link.LanguageId, ct)).ConfigureAwait(false);
            danish = await IsDanishAsync(link.LanguageId, ct).ConfigureAwait(false);
        }
        catch (ComplianceRequestException e) when (e.StatusCode == StatusCodes.Status404NotFound)
        {
            // The property was removed between the lookup and the read: as dead as any other code.
            return NotFound();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "The public shared calendar of property {PropertyId} could not be answered",
                link.PropertyId);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        Response.Headers.ContentLanguage = danish ? "da" : "en-US";
        return Ok(answer);
    }

    private async Task<bool> IsDanishAsync(int languageId, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Languages.AsNoTracking()
            .AnyAsync(x => x.Id == languageId && x.LanguageCode == "da", ct)
            .ConfigureAwait(false);
    }
}
