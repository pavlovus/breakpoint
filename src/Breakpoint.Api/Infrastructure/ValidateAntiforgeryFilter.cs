using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// Validates the antiforgery header on every unsafe request (FR-01 AC3). MVC's built-in
/// <c>AutoValidateAntiforgeryToken</c> lives in the Razor view stack, which this API doesn't load.
/// Opt out per controller with <see cref="IgnoreAntiforgeryTokenAttribute"/> (agent and CI endpoints,
/// which authenticate with bearer schemes and therefore have no CSRF surface).
/// </summary>
internal sealed class ValidateAntiforgeryFilter(IAntiforgery antiforgery) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
        {
            return;
        }

        // The innermost (most specific) policy wins, like MVC's own antiforgery attributes.
        if (context.Filters.OfType<IAntiforgeryPolicy>().LastOrDefault() is IgnoreAntiforgeryTokenAttribute)
        {
            return;
        }

        if (!await antiforgery.IsRequestValidAsync(context.HttpContext))
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Missing or invalid antiforgery token. Reload the page and try again.",
            })
            { StatusCode = StatusCodes.Status400BadRequest };
        }
    }
}
