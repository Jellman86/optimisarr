using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Optimisarr.Api.Security;
using Optimisarr.Api.Setup;
using Optimisarr.Data;

namespace Optimisarr.Tests;

[Collection(TokenedApiCollection.Name)]
public sealed class SecurityHeadersTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    [Fact]
    public void Policy_disallows_inline_or_eval_scripts_framing_and_forced_https_upgrades()
    {
        var directives = ParseDirectives(SecurityHeaders.ContentSecurityPolicy);

        Assert.Equal("'self'", directives["default-src"]);
        Assert.Equal("'self'", directives["script-src"]);
        Assert.DoesNotContain("'unsafe-inline'", directives["script-src"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'unsafe-eval'", directives["script-src"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'self'", directives["style-src"]);
        Assert.Contains("'unsafe-inline'", directives["style-src"]);
        Assert.Contains("'self'", directives["img-src"]);
        Assert.Contains("data:", directives["img-src"]);
        Assert.Contains("blob:", directives["img-src"]);
        Assert.Contains("'self'", directives["media-src"]);
        Assert.Contains("blob:", directives["media-src"]);
        Assert.Contains("'self'", directives["font-src"]);
        Assert.Contains("'self'", directives["connect-src"]);
        Assert.Contains("ws:", directives["connect-src"]);
        Assert.Contains("wss:", directives["connect-src"]);
        Assert.Equal("'none'", directives["object-src"]);
        Assert.Equal("'none'", directives["frame-src"]);
        Assert.Equal("'none'", directives["frame-ancestors"]);
        Assert.Equal("'self'", directives["base-uri"]);
        Assert.Equal("'self'", directives["form-action"]);
        Assert.DoesNotContain("upgrade-insecure-requests", SecurityHeaders.ContentSecurityPolicy, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apply_sets_all_required_headers_idempotently()
    {
        var headers = new HeaderDictionary();

        SecurityHeaders.Apply(headers);
        SecurityHeaders.Apply(headers);

        Assert.Equal("nosniff", Assert.Single(headers["X-Content-Type-Options"]));
        Assert.Equal("DENY", Assert.Single(headers["X-Frame-Options"]));
        Assert.Equal("no-referrer", Assert.Single(headers["Referrer-Policy"]));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(headers["Permissions-Policy"]));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(headers["Content-Security-Policy"]));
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
    public async Task Ready_failure_responses_stay_generic_and_never_leak_paths_tools_or_exceptions()
    {
        var root = Directory.CreateTempSubdirectory("optimisarr-ready-redaction-").FullName;
        var work = Path.Combine(root, "work");
        var missingTrash = Path.Combine(root, "secret-trash-sentinel-path");
        Directory.CreateDirectory(work);
        var oldWork = Environment.GetEnvironmentVariable("OPTIMISARR_WORK_DIR");
        var oldTrash = Environment.GetEnvironmentVariable("OPTIMISARR_TRASH_DIR");

        try
        {
            // 1. Missing/unwritable path stays generic and hides the raw path.
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", work);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", missingTrash);
            using var client = api.CreateClient();
            using var missingPathResponse = await client.GetAsync("/api/ready");
            var missingPathBody = await missingPathResponse.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, missingPathResponse.StatusCode);
            AssertSecurityHeaders(missingPathResponse);
            Assert.Equal("Service is not ready.", JsonNode.Parse(missingPathBody)!["detail"]!.GetValue<string>());
            Assert.DoesNotContain(missingTrash, missingPathBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret-trash-sentinel-path", missingPathBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("not writable", missingPathBody, StringComparison.OrdinalIgnoreCase);

            // 2. Missing required tools stay generic and hide tool names.
            Directory.CreateDirectory(missingTrash);
            await using (var missingToolsHost = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRequiredToolsGate>();
                services.AddSingleton<IRequiredToolsGate>(new StubRequiredTools(["FFmpeg", "ffprobe"]));
            })))
            {
                using var toolsClient = missingToolsHost.CreateClient();
                using var response = await toolsClient.GetAsync("/api/ready");
                var body = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                AssertSecurityHeaders(response);
                Assert.Equal("Service is not ready.", JsonNode.Parse(body)!["detail"]!.GetValue<string>());
                Assert.DoesNotContain("FFmpeg", body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("ffprobe", body, StringComparison.OrdinalIgnoreCase);
            }

            // 3. Unexpected exceptions during readiness checks return generic 503 with zero leak.
            await using (var throwingHost = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRequiredToolsGate>();
                services.AddSingleton<IRequiredToolsGate>(new ThrowingRequiredTools(
                    new InvalidOperationException("Internal failure probing /var/secret/optimisarr.db")));
            })))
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
    public async Task Protected_diagnostics_retains_operational_detail_behind_admin_token()
    {
        using var anonymous = api.CreateClient();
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
        Assert.NotNull(bundle["tools"]);
        Assert.NotNull(bundle["hardware"]);
        Assert.NotNull(bundle["stats"]);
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
}
