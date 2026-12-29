namespace Breakpoint.Api.Infrastructure;

/// <summary>Browser-side defences on every response (§17, ADR-045).</summary>
internal static class SecurityHeaders
{
    /// <summary>
    /// Scripts, styles, fonts and connections from this origin only ('self' covers the hub's wss: too). The one
    /// exception is <c>data:</c> images: the select's chevron is an inline SVG in the stylesheet.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    public static IApplicationBuilder UseSecurityHeaders(this WebApplication app)
    {
        // Scalar (Development only) needs inline scripts; nothing else is exempt.
        var exemptApiReference = app.Environment.IsDevelopment();
        return app.Use((context, next) =>
        {
            var withPolicy = !(exemptApiReference && context.Request.Path.StartsWithSegments("/scalar", StringComparison.OrdinalIgnoreCase));
            // When the response starts, not now: the exception handler clears headers that were set earlier.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                if (withPolicy)
                {
                    headers.ContentSecurityPolicy = ContentSecurityPolicy;
                }

                headers.XContentTypeOptions = "nosniff";
                // A shared report's URL holds its token: never send it to another site.
                headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });
            return next(context);
        });
    }
}
