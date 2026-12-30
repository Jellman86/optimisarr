using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Security;
using Optimisarr.Api.Setup;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

internal static class HealthEndpoints
{
    private const string NotReadyDetail = "Service is not ready.";

    public static void MapHealthEndpoints(this WebApplication app, string? adminToken, string configDirectory)
    {
        app.MapGet("/api/health", () => Results.Ok(new
        {
            status = "healthy",
            service = "optimisarr",
            version = typeof(Program).Assembly.GetName().Version?.ToString(),
            checkedAt = DateTimeOffset.UtcNow
        }))
        .WithName("GetHealth");

        app.MapGet("/api/ready", async (
            OptimisarrDbContext db,
            IRequiredToolsGate requiredTools,
            IHostEnvironment environment,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("Optimisarr.Readiness");
            var failures = new List<string>();
            try
            {
                if (!await db.Database.CanConnectAsync(cancellationToken))
                {
                    failures.Add("database is unavailable");
                }

                foreach (var path in new[] { configDirectory, WorkPaths.Resolve(environment), TrashPaths.Resolve(environment) })
                {
                    if (!Directory.Exists(path) || !PathAccessProbe.CanWrite(path))
                    {
                        failures.Add($"required path is not writable: {path}");
                    }
                }

                var unavailableTools = await requiredTools.MissingAsync(cancellationToken);
                if (unavailableTools.Count > 0)
                {
                    failures.Add($"required tools unavailable: {string.Join(", ", unavailableTools)}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Readiness check failed with an unexpected error.");
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: NotReadyDetail);
            }

            if (failures.Count == 0)
            {
                return Results.Ok(new { status = "ready" });
            }

            // Keep public unauthenticated readiness failures generic; full operational detail stays
            // in server logs and protected /api/diagnostics.
            logger.LogWarning("Readiness check failed: {Failures}", string.Join("; ", failures));
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: NotReadyDetail);
        })
        .WithName("GetReadiness");

        app.MapGet("/api/auth/status", () => Results.Ok(new
        {
            required = AdminTokenAuth.Required(adminToken)
        }))
        .WithName("GetAuthStatus");

        app.MapSettingsEndpoints();

        app.MapSetupEndpoints(configDirectory);

        app.MapIntegrationEndpoints();
    }
}
