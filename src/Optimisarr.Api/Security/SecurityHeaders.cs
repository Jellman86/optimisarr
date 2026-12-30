namespace Optimisarr.Api.Security;

/// <summary>
/// Defensive HTTP response headers applied to every server response (SPA HTML, static assets,
/// API JSON, media range streams, and errors). Keeps script execution strictly same-origin
/// without inline scripts or eval, disables framing, and avoids forcing HTTPS upgrades so
/// plain-HTTP LAN deployments continue to work.
/// </summary>
public static class SecurityHeaders
{
    public const string XContentTypeOptions = "nosniff";
    public const string XFrameOptions = "DENY";
    public const string ReferrerPolicy = "no-referrer";
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=()";
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src 'self' blob:; font-src 'self' data:; connect-src 'self' ws: wss:; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    public static void Apply(IHeaderDictionary headers)
    {
        headers.XContentTypeOptions = XContentTypeOptions;
        headers.XFrameOptions = XFrameOptions;
        headers["Referrer-Policy"] = ReferrerPolicy;
        headers["Permissions-Policy"] = PermissionsPolicy;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            Apply(context.Response.Headers);
            context.Response.OnStarting(() =>
            {
                Apply(context.Response.Headers);
                return Task.CompletedTask;
            });
            await next();
        });
}
