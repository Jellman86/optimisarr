using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Optimisarr.Api.Security;
using Optimisarr.Api.Setup;
using Optimisarr.Data;

namespace Optimisarr.Tests;

[Collection(TokenedApiCollection.Name)]
public sealed class SecurityHeadersTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    [Fact]
    public void Policy_disallows_inline_or_eval_scripts_wildcard_sockets_framing_and_forced_https_upgrades()
    {
        var directives = ParseDirectives(SecurityHeaders.ContentSecurityPolicy);

        Assert.Equal("'self'", directives["default-src"]);
        Assert.Equal("'self'", directives["script-src"]);
        Assert.DoesNotContain("'unsafe-inline'", directives["script-src"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'unsafe-eval'", directives["script-src"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("'self' 'unsafe-inline'", directives["style-src"]);
        Assert.Equal("'self' data:", directives["img-src"]);
        Assert.Equal("'self'", directives["media-src"]);
        Assert.Equal("'self'", directives["font-src"]);
        Assert.Equal("'self'", directives["connect-src"]);
        Assert.DoesNotContain("ws:", directives["connect-src"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wss:", directives["connect-src"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("'none'", directives["object-src"]);
        Assert.Equal("'none'", directives["frame-src"]);
        Assert.Equal("'none'", directives["frame-ancestors"]);
        Assert.Equal("'self'", directives["base-uri"]);
        Assert.Equal("'self'", directives["form-action"]);
        Assert.DoesNotContain("upgrade-insecure-requests", SecurityHeaders.ContentSecurityPolicy, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_sets_all_required_headers_idempotently_and_preserves_stricter_overrides()
    {
        var headers = new HeaderDictionary();

        SecurityHeaders.Apply(headers);
        SecurityHeaders.Apply(headers);

        Assert.Equal("nosniff", Assert.Single(headers["X-Content-Type-Options"]));
        Assert.Equal("DENY", Assert.Single(headers["X-Frame-Options"]));
        Assert.Equal("no-referrer", Assert.Single(headers["Referrer-Policy"]));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(headers["Permissions-Policy"]));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(headers["Content-Security-Policy"]));

        const string stricterCsp = "default-src 'none'; frame-ancestors 'none'";
        var customHeaders = new HeaderDictionary
        {
            ["Content-Security-Policy"] = stricterCsp
        };

        SecurityHeaders.Apply(customHeaders);

        Assert.Equal(stricterCsp, Assert.Single(customHeaders["Content-Security-Policy"]));
        Assert.Equal("nosniff", Assert.Single(customHeaders["X-Content-Type-Options"]));
        Assert.Equal("DENY", Assert.Single(customHeaders["X-Frame-Options"]));
        Assert.Equal("no-referrer", Assert.Single(customHeaders["Referrer-Policy"]));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(customHeaders["Permissions-Policy"]));
    }

    [Fact]
    public async Task Middleware_preserves_stricter_endpoint_headers_and_hardens_unhandled_500_responses()
    {
        var logs = new CapturingLoggerProvider();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.AddProvider(logs);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        app.UseSecurityHeaders();
        app.MapGet("/strict", (HttpContext context) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/boom", () =>
        {
            throw new InvalidOperationException("Sensitive failure at /var/secret/internal.db");
        });
        app.MapGet("/reset", () =>
        {
            throw new ConnectionResetException("Peer reset connection.");
        });

        await app.StartAsync();
        using var client = app.GetTestClient();

        using var strict = await client.GetAsync("/strict");
        Assert.Equal(HttpStatusCode.OK, strict.StatusCode);
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", Assert.Single(strict.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(strict.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(strict.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(strict.Headers.GetValues("Referrer-Policy")));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(strict.Headers.GetValues("Permissions-Policy")));

        await Assert.ThrowsAsync<ConnectionResetException>(() => client.GetAsync("/reset"));
        Assert.DoesNotContain(logs.Entries, entry =>
            entry.Category == "Optimisarr.Api.SecurityHeaders" && entry.Level == LogLevel.Error);

        using var boom = await client.GetAsync("/boom");
        var boomBody = await boom.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, boom.StatusCode);
        AssertSecurityHeaders(boom);
        Assert.DoesNotContain("InvalidOperationException", boomBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/var/secret/internal.db", boomBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", boomBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logs.Entries, entry =>
            entry.Category == "Optimisarr.Api.SecurityHeaders" && entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Unhandled_api_500_responses_carry_security_headers_and_never_leak_exceptions()
    {
        await using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRequiredToolsGate>();
            services.AddSingleton<IRequiredToolsGate>(new ThrowingRequiredTools(
                new InvalidOperationException("Sensitive setup crash at /var/secret/tools")));
        }));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);

        using var restart = await client.PostAsync("/api/setup/restart", content: null);
        Assert.Equal(HttpStatusCode.OK, restart.StatusCode);

        using var response = await client.PostAsync("/api/setup/complete", content: null);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertSecurityHeaders(response);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/var/secret/tools", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Security_headers_are_present_on_spa_html_static_assets_and_spa_fallback()
    {
        var webRoot = Directory.CreateTempSubdirectory("optimisarr-wwwroot-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><html><head><script id=\"theme-boot\" src=\"/theme-boot.js\"></script></head><body><div id=\"app\"></div></body></html>");
            await File.WriteAllTextAsync(Path.Combine(webRoot, "theme-boot.js"), "document.documentElement.dataset.scheme='pulse';");

            await using var host = api.WithWebHostBuilder(builder => builder.UseWebRoot(webRoot));
            using var client = host.CreateClient();

            using var root = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, root.StatusCode);
            Assert.Equal("text/html", root.Content.Headers.ContentType?.MediaType);
            AssertSecurityHeaders(root);

            using var fallback = await client.GetAsync("/settings/about");
            Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
            Assert.Equal("text/html", fallback.Content.Headers.ContentType?.MediaType);
            AssertSecurityHeaders(fallback);

            using var bootScript = await client.GetAsync("/theme-boot.js");
            Assert.Equal(HttpStatusCode.OK, bootScript.StatusCode);
            Assert.True(bootScript.Headers.CacheControl?.NoStore);
            AssertSecurityHeaders(bootScript);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Security_headers_are_present_on_api_json_exports_and_error_responses()
    {
        using var anonymous = api.CreateClient();
        using var authenticated = api.CreateClient();
        authenticated.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);

        using var health = await anonymous.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        AssertSecurityHeaders(health);

        using var unauthorized = await anonymous.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        AssertSecurityHeaders(unauthorized);

        using var settings = await authenticated.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        AssertSecurityHeaders(settings);

        using var export = await authenticated.GetAsync("/api/settings/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        AssertSecurityHeaders(export);

        using var notFound = await authenticated.GetAsync("/api/jobs/999999");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        AssertSecurityHeaders(notFound);

        using var badRequest = await authenticated.GetAsync("/api/fs/browse?path=/nonexistent-optimisarr-path-999999");
        Assert.Equal(HttpStatusCode.BadRequest, badRequest.StatusCode);
        AssertSecurityHeaders(badRequest);
    }

    [Fact]
    public async Task Security_headers_are_present_on_media_range_responses()
    {
        var libraryRoot = Path.Combine(api.LibraryDirectory, "headers-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(libraryRoot);
        var mediaPath = Path.Combine(libraryRoot, "clip.mp4");
        await File.WriteAllBytesAsync(mediaPath, [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);

        int libraryId;
        int mediaId;
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Data.Library { Name = "Headers range " + Guid.NewGuid().ToString("N"), Path = libraryRoot };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            libraryId = library.Id;

            var media = new MediaFile
            {
                LibraryId = libraryId,
                Path = mediaPath,
                RelativePath = "clip.mp4",
                SizeBytes = 10,
                ModifiedAt = DateTimeOffset.UtcNow,
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();
            mediaId = media.Id;
        }

        try
        {
            using var client = api.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/media/{mediaId}/content");
            request.Headers.Range = new RangeHeaderValue(0, 3);
            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(new byte[] { 0, 1, 2, 3 }, await response.Content.ReadAsByteArrayAsync());
            AssertSecurityHeaders(response);
        }
        finally
        {
            using var cleanup = api.Services.CreateScope();
            var db = cleanup.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            db.MediaFiles.RemoveRange(db.MediaFiles.Where(m => m.Id == mediaId));
            db.Libraries.RemoveRange(db.Libraries.Where(l => l.Id == libraryId));
            await db.SaveChangesAsync();
            Directory.Delete(libraryRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Ready_failure_responses_stay_generic_and_log_specific_causes_server_side()
    {
        var root = Directory.CreateTempSubdirectory("optimisarr-ready-redaction-").FullName;
        var work = Path.Combine(root, "work");
        var missingTrash = Path.Combine(root, "secret-trash-sentinel-path");
        Directory.CreateDirectory(work);
        var oldWork = Environment.GetEnvironmentVariable("OPTIMISARR_WORK_DIR");
        var oldTrash = Environment.GetEnvironmentVariable("OPTIMISARR_TRASH_DIR");

        try
        {
            // 1. Missing/unwritable path stays generic publicly while server warning log names the exact path.
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", work);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", missingTrash);
            var pathLogs = new CapturingLoggerProvider();
            await using (var pathHost = api.WithWebHostBuilder(builder =>
                builder.ConfigureLogging(logging => logging.AddProvider(pathLogs))))
            {
                using var client = pathHost.CreateClient();
                using var missingPathResponse = await client.GetAsync("/api/ready");
                var missingPathBody = await missingPathResponse.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, missingPathResponse.StatusCode);
                AssertSecurityHeaders(missingPathResponse);
                Assert.Equal("Service is not ready.", JsonNode.Parse(missingPathBody)!["detail"]!.GetValue<string>());
                Assert.DoesNotContain(missingTrash, missingPathBody, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret-trash-sentinel-path", missingPathBody, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("not writable", missingPathBody, StringComparison.OrdinalIgnoreCase);

                Assert.Contains(pathLogs.Entries, entry =>
                    entry.Category == "Optimisarr.Readiness"
                    && entry.Level == LogLevel.Warning
                    && entry.Message.Contains(missingTrash, StringComparison.Ordinal));
            }

            // 2. Missing required tools stay generic publicly while server warning log names the missing tools.
            Directory.CreateDirectory(missingTrash);
            var toolLogs = new CapturingLoggerProvider();
            await using (var missingToolsHost = api.WithWebHostBuilder(builder =>
            {
                builder.ConfigureLogging(logging => logging.AddProvider(toolLogs));
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IRequiredToolsGate>();
                    services.AddSingleton<IRequiredToolsGate>(new StubRequiredTools(["FFmpeg", "ffprobe"]));
                });
            }))
            {
                using var toolsClient = missingToolsHost.CreateClient();
                using var response = await toolsClient.GetAsync("/api/ready");
                var body = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                AssertSecurityHeaders(response);
                Assert.Equal("Service is not ready.", JsonNode.Parse(body)!["detail"]!.GetValue<string>());
                Assert.DoesNotContain("FFmpeg", body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("ffprobe", body, StringComparison.OrdinalIgnoreCase);

                Assert.Contains(toolLogs.Entries, entry =>
                    entry.Category == "Optimisarr.Readiness"
                    && entry.Level == LogLevel.Warning
                    && entry.Message.Contains("FFmpeg", StringComparison.Ordinal)
                    && entry.Message.Contains("ffprobe", StringComparison.Ordinal));
            }

            // 3. Unexpected exceptions return generic 503 publicly while server error log records the exception.
            var errorLogs = new CapturingLoggerProvider();
            await using (var throwingHost = api.WithWebHostBuilder(builder =>
            {
                builder.ConfigureLogging(logging => logging.AddProvider(errorLogs));
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IRequiredToolsGate>();
                    services.AddSingleton<IRequiredToolsGate>(new ThrowingRequiredTools(
                        new InvalidOperationException("Internal failure probing /var/secret/optimisarr.db")));
                });
            }))
            {
                using var throwingClient = throwingHost.CreateClient();
                using var response = await throwingClient.GetAsync("/api/ready");
                var body = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                AssertSecurityHeaders(response);
                Assert.Equal("Service is not ready.", JsonNode.Parse(body)!["detail"]!.GetValue<string>());
                Assert.DoesNotContain("InvalidOperationException", body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("/var/secret/optimisarr.db", body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);

                Assert.Contains(errorLogs.Entries, entry =>
                    entry.Category == "Optimisarr.Readiness"
                    && entry.Level == LogLevel.Error
                    && entry.Exception is InvalidOperationException
                    && entry.Exception.Message.Contains("/var/secret/optimisarr.db", StringComparison.Ordinal));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", oldWork);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", oldTrash);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Protected_diagnostics_retains_readiness_and_failing_path_detail_while_public_ready_stays_generic()
    {
        var root = Directory.CreateTempSubdirectory("optimisarr-diagnostics-readiness-").FullName;
        var work = Path.Combine(root, "work");
        var missingTrash = Path.Combine(root, "missing-quarantine-dir");
        Directory.CreateDirectory(work);
        var oldWork = Environment.GetEnvironmentVariable("OPTIMISARR_WORK_DIR");
        var oldTrash = Environment.GetEnvironmentVariable("OPTIMISARR_TRASH_DIR");

        try
        {
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", work);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", missingTrash);

            using var anonymous = api.CreateClient();
            using var readyResponse = await anonymous.GetAsync("/api/ready");
            var readyBody = await readyResponse.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, readyResponse.StatusCode);
            AssertSecurityHeaders(readyResponse);
            Assert.Equal("Service is not ready.", JsonNode.Parse(readyBody)!["detail"]!.GetValue<string>());
            Assert.DoesNotContain(missingTrash, readyBody, StringComparison.OrdinalIgnoreCase);

            using var denied = await anonymous.GetAsync("/api/diagnostics");
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            AssertSecurityHeaders(denied);

            using var authenticated = api.CreateClient();
            authenticated.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
            using var response = await authenticated.GetAsync("/api/diagnostics");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertSecurityHeaders(response);

            var bundle = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            var environment = bundle["environment"]!.AsObject();
            Assert.False(string.IsNullOrWhiteSpace(environment["configPath"]!.GetValue<string>()));
            Assert.False(string.IsNullOrWhiteSpace(environment["operatingSystem"]!.GetValue<string>()));
            Assert.False(string.IsNullOrWhiteSpace(environment["framework"]!.GetValue<string>()));
            Assert.True(environment["configWritable"]!.GetValue<bool>());

            var readiness = bundle["readiness"]!.AsObject();
            Assert.False(readiness["ready"]!.GetValue<bool>());
            Assert.True(readiness["databaseAvailable"]!.GetValue<bool>());
            var paths = readiness["paths"]!.AsArray().Select(node => node!.AsObject()).ToList();
            var quarantine = Assert.Single(paths, path => path["role"]!.GetValue<string>() == "quarantine");
            Assert.Equal(missingTrash, quarantine["path"]!.GetValue<string>());
            Assert.False(quarantine["exists"]!.GetValue<bool>());
            Assert.False(quarantine["writable"]!.GetValue<bool>());
            var failures = readiness["failures"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
            Assert.Contains(failures, failure => failure.Contains(missingTrash, StringComparison.Ordinal));
            Assert.NotNull(bundle["tools"]);
            Assert.NotNull(bundle["hardware"]);
            Assert.NotNull(bundle["stats"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", oldWork);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", oldTrash);
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(response.Headers.GetValues("Permissions-Policy")));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    private static Dictionary<string, string> ParseDirectives(string csp) =>
        csp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToDictionary(parts => parts[0], parts => parts.Length > 1 ? parts[1] : string.Empty, StringComparer.OrdinalIgnoreCase);

    private sealed class StubRequiredTools(IReadOnlyList<string> missing) : IRequiredToolsGate
    {
        public Task<IReadOnlyList<string>> MissingAsync(CancellationToken cancellationToken) => Task.FromResult(missing);
    }

    private sealed class ThrowingRequiredTools(Exception exception) : IRequiredToolsGate
    {
        public Task<IReadOnlyList<string>> MissingAsync(CancellationToken cancellationToken) => Task.FromException<IReadOnlyList<string>>(exception);
    }

    private sealed record CapturedLog(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<CapturedLog> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Entries);

        public void Dispose() { }

        private sealed class CapturingLogger(string category, ConcurrentQueue<CapturedLog> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                entries.Enqueue(new CapturedLog(category, logLevel, formatter(state, exception), exception));
        }
    }
}
