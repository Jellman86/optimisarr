using Microsoft.AspNetCore.Connections;

namespace Optimisarr.Api.Security;

/// <summary>
/// Defensive HTTP response headers applied to every server response (SPA HTML, static assets,
/// API JSON, media range streams, and errors). Keeps script execution strictly same-origin
/// without inline scripts or eval, disables framing, restricts connections/media/fonts to
/// same-origin, and avoids forcing HTTPS upgrades so plain-HTTP LAN deployments continue to work.
/// </summary>
public static class SecurityHeaders
{
    public const string XContentTypeOptions = "nosniff";
    public const string XFrameOptions = "DENY";
    public const string ReferrerPolicy = "no-referrer";
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=()";
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; media-src 'self'; font-src 'self'; connect-src 'self'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    /// <summary>
    /// Sets each baseline security header only when absent, preserving any stricter
    /// endpoint-specific override already placed on the response.
    /// </summary>
    public static void Apply(IHeaderDictionary headers)
    {
        SetIfMissing(headers, "X-Content-Type-Options", XContentTypeOptions);
        SetIfMissing(headers, "X-Frame-Options", XFrameOptions);
        SetIfMissing(headers, "Referrer-Policy", ReferrerPolicy);
        SetIfMissing(headers, "Permissions-Policy", PermissionsPolicy);
        SetIfMissing(headers, "Content-Security-Policy", ContentSecurityPolicy);
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                Apply(context.Response.Headers);
                return Task.CompletedTask;
            });

            try
            {
                await next();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (ConnectionResetException)
            {
                throw;
            }
            catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                Apply(context.Response.Headers);
                await Results.Problem(statusCode: exception.StatusCode).ExecuteAsync(context);
            }
            catch (Exception exception) when (!context.Response.HasStarted)
            {
                var logger = context.RequestServices
                    .GetService<ILoggerFactory>()
                    ?.CreateLogger("Optimisarr.Api.SecurityHeaders");
                var endpoint = context.GetEndpoint()?.DisplayName ?? "(unmatched)";
                logger?.LogError(exception, "Unhandled exception processing endpoint {Endpoint} (request {TraceId}).",
                    endpoint, context.TraceIdentifier);

                context.Response.Clear();
                Apply(context.Response.Headers);
                await Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "An unexpected error occurred.")
                    .ExecuteAsync(context);
            }
        });

    private static void SetIfMissing(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }
}
