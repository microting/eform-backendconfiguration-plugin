#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Sentry;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;

/// <summary>
/// How the compliance-module controllers answer: a <see cref="ComplianceRequestException"/> is an answer (its HTTP
/// status and the localized reasons), anything else goes to Sentry and answers a generic failure.
/// </summary>
internal static class ComplianceModuleResponses
{
    internal static async Task<TResult> RunAsync<TResult>(ControllerBase controller,
        IBackendConfigurationLocalizationService localization, Func<Task<TResult>> action,
        Func<string, TResult> failure)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ComplianceRequestException e)
        {
            SetStatus(controller, e.StatusCode);
            return failure(string.Join(" ", e.ErrorKeys.Select(localization.GetString)));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return failure(localization.GetString(ComplianceTemplateErrors.UnexpectedError));
        }
    }

    /// <summary>
    /// As <see cref="RunAsync{TResult}"/>, but a refusal answers HTTP 200 with the failure result: the host's
    /// HttpErrorInterceptor drops the body of a 400 or 409, so the screen could not show the reason. Optionally one
    /// refusal (<c>keepStatusForKey</c>) keeps its HTTP status.
    /// </summary>
    internal static async Task<TResult> RunRefusalsAsResultAsync<TResult>(
        IBackendConfigurationLocalizationService localization, Func<Task<TResult>> action,
        Func<string, TResult> failure, ControllerBase? keepStatusOf = null, string? keepStatusForKey = null)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ComplianceRequestException e)
        {
            // One refusal may keep its HTTP status (part 3's 409 "Luk kontrollerne på stedet?" the dialog asks on).
            if (keepStatusOf != null && keepStatusForKey != null && e.ErrorKeys.Contains(keepStatusForKey))
            {
                SetStatus(keepStatusOf, e.StatusCode);
            }

            return failure(string.Join(" ", e.ErrorKeys.Select(localization.GetString)));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return failure(localization.GetString(ComplianceTemplateErrors.UnexpectedError));
        }
    }

    /// <summary>A missing or unreadable JSON body binds to null (no [ApiController]): 400.</summary>
    internal static TBody Required<TBody>(TBody? body) where TBody : class =>
        body ?? throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.RequestBodyRequired);

    private static void SetStatus(ControllerBase controller, int statusCode)
    {
        if (controller.HttpContext != null)
        {
            controller.Response.StatusCode = statusCode;
        }
    }
}
