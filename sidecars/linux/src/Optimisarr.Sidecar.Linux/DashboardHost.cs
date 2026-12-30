using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Connections;

namespace Optimisarr.Sidecar.Linux;

public sealed record PairRequest(string? Server, string? Code);

public static class DashboardHost
{
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=()";
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'none'";

    private static void ApplySecurityHeaders(IHeaderDictionary headers)
    {
        SetIfMissing(headers, "Cache-Control", "no-store");
        SetIfMissing(headers, "X-Content-Type-Options", "nosniff");
        SetIfMissing(headers, "X-Frame-Options", "DENY");
        SetIfMissing(headers, "Referrer-Policy", "no-referrer");
        SetIfMissing(headers, "Permissions-Policy", PermissionsPolicy);
        SetIfMissing(headers, "Content-Security-Policy", ContentSecurityPolicy);
    }

    private static void SetIfMissing(IHeaderDictionary headers, string name, string value)
    {
        if (!headers.ContainsKey(name))
        {
            headers[name] = value;
        }
    }

    public static WebApplication Create(WorkerDashboard dashboard, string? urls = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseUrls(urls ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://127.0.0.1:8788");
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                ApplySecurityHeaders(context.Response.Headers);
                return Task.CompletedTask;
            });

            try
            {
                await next(context);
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
                ApplySecurityHeaders(context.Response.Headers);
                await Results.Problem(statusCode: exception.StatusCode).ExecuteAsync(context);
            }
            catch (Exception exception) when (!context.Response.HasStarted)
            {
                var logger = context.RequestServices
                    .GetService<ILoggerFactory>()
                    ?.CreateLogger("Optimisarr.Sidecar.Linux.DashboardHost");
                var endpoint = context.GetEndpoint()?.DisplayName ?? "(unmatched)";
                logger?.LogError(exception, "Unhandled exception processing endpoint {Endpoint} (request {TraceId}).",
                    endpoint, context.TraceIdentifier);

                context.Response.Clear();
                ApplySecurityHeaders(context.Response.Headers);
                await Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "An unexpected error occurred.")
                    .ExecuteAsync(context);
            }
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
        app.MapGet("/api/sidecar/status", () =>
        {
            dashboard.Viewed();
            return dashboard.Snapshot(ScratchStorage.Read(dashboard.ScratchPath));
        });
        app.MapGet("/api/sidecar/jobs/{id:int}/preview", (int id) =>
            dashboard.ReadPreview(id) is { } jpeg ? Results.File(jpeg, "image/jpeg") : Results.NotFound());
        app.MapGet("/api/sidecar/jobs/{id:int}/artwork", (int id) =>
            dashboard.ReadArtwork(id) is { } artwork ? Results.File(artwork.Bytes, artwork.ContentType) : Results.NotFound());
        // The only write, and only while the worker has no credential. A JSON body already keeps a
        // plain cross-site form out (415); the fetch-metadata check refuses scripted ones too.
        app.MapPost("/api/sidecar/pair", async (PairRequest request, HttpContext context) =>
        {
            if (context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
                return Results.Json(new { error = "Pair this worker from its own page." }, statusCode: StatusCodes.Status403Forbidden);
            var attempt = await dashboard.Pairing.SubmitAsync(request.Server, request.Code);
            return attempt.Problem is null
                ? Results.Ok(new { paired = true })
                : Results.Json(new { error = attempt.Problem }, statusCode: attempt.StatusCode);
        });
        return app;
    }
}
