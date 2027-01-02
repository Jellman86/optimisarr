using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Settings;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>The integration rules as an API client meets them: what is refused, how, and what stays stored.</summary>
[Collection(TokenedApiCollection.Name)]
public sealed class IntegrationValidationEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api) : IAsyncLifetime
{
    // The host is shared with other test classes, so every row this one makes carries its own mark.
    private readonly string _mark = Guid.NewGuid().ToString("N");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        await db.ActivityWatchers.Where(watcher => watcher.Name.Contains(_mark)).ExecuteDeleteAsync();
        await db.NotificationTargets.Where(target => target.Name.Contains(_mark)).ExecuteDeleteAsync();
        await db.ArrConnections.Where(connection => connection.Name.Contains(_mark)).ExecuteDeleteAsync();
    }

    public static TheoryData<string, string, object, object, string> Integrations => new()
    {
        {
            "/api/activity-watchers", "watcher.validation",
            new { type = "Jellyfin", baseUrl = "http://jellyfin:8096", apiToken = "stored-secret" },
            new { type = "Jellyfin", baseUrl = "ftp://jellyfin", apiToken = "other-secret" },
            "Base URL must be an absolute http(s) URL"
        },
        {
            "/api/notification-targets", "notification.validation",
            new { type = "Ntfy", url = "https://ntfy.example.com/x", token = "stored-secret" },
            new { type = "Ntfy", url = "ftp://ntfy/other-secret", token = "other-secret" },
            "URL must be an absolute http(s) URL"
        },
        {
            "/api/notification-targets", "notification.validation",
            new { type = "Telegram", url = "-1001234567890", token = "123456:stored-secret" },
            new { type = "Telegram", url = "https://t.me/other-secret", token = "123456:other-secret" },
            "Telegram chat ID must be a numeric ID or an @channel username"
        },
        {
            "/api/arr-connections", "arr.validation",
            new { type = "Sonarr", baseUrl = "http://sonarr:8989", apiKey = "stored-secret" },
            new { type = "Sonarr", baseUrl = "sonarr:8989", apiKey = "other-secret" },
            "Base URL must be an absolute http(s) URL"
        }
    };

    [Theory]
    [MemberData(nameof(Integrations))]
    public async Task A_refused_save_names_the_field_and_changes_nothing(
        string route, string code, object good, object bad, string reason)
    {
        using var client = Admin();
        using var created = await client.PostAsJsonAsync(route, Named(good));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var before = await StoredAsync();

        using var refusedCreate = await client.PostAsJsonAsync(route, Named(bad));
        using var refusedUpdate = await client.PutAsJsonAsync($"{route}/{id}", Named(bad));

        foreach (var refused in new[] { refusedCreate, refusedUpdate })
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var body = await refused.Content.ReadAsStringAsync();
            Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
            Assert.StartsWith(reason, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
            Assert.DoesNotContain("other-secret", body);
        }

        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task A_refused_import_lists_each_bad_entry_and_changes_nothing()
    {
        using var client = Admin();
        var before = await StoredAsync();

        using var refused = await client.PostAsJsonAsync("/api/settings/import", new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), [],
            [
                new ActivityWatcherSnapshot($"Good {_mark}", "Plex", "http://plex:32400", true, true),
                new ActivityWatcherSnapshot($"Bad {_mark}", "Plex", "ftp://plex/a-secret", true, true, "a-secret")
            ],
            [new NotificationTargetSnapshot($"Chat {_mark}", "Telegram", "@optimisarr_alerts", true, true, true, "a-secret")],
            [new ArrConnectionSnapshot($"Radarr {_mark}", "Radarr", "radarr/a-secret", true, "a-secret")]));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.DoesNotContain("a-secret", body);
        var error = JsonDocument.Parse(body).RootElement;
        Assert.Equal("settings.import.invalid", error.GetProperty("code").GetString());
        Assert.Collection(
            error.GetProperty("details").EnumerateArray().Select(detail => detail.GetString()!),
            detail => Assert.StartsWith("Activity watcher #2: Base URL must", detail),
            detail => Assert.StartsWith("Notification target #1: Telegram bot token must", detail),
            detail => Assert.StartsWith("Sonarr/Radarr connection #1: Base URL must", detail));
        Assert.Equal(before, await StoredAsync());
    }

    [Theory]
    [InlineData("https://control-\nsecret@media.example:8096")]
    [InlineData("https://control-\rsecret@media.example:8096")]
    [InlineData("https://control-\tsecret@media.example:8096")]
    [InlineData("http://media.example:8096/path\ncontrol-secret")]
    public async Task Endpoints_and_import_refuse_urls_with_embedded_control_characters(string badUrl)
    {
        using var client = Admin();
        var before = await StoredAsync();

        using var watcher = await client.PostAsJsonAsync("/api/activity-watchers",
            Named(new { type = "Jellyfin", baseUrl = badUrl, apiToken = "stored-secret" }));
        using var target = await client.PostAsJsonAsync("/api/notification-targets",
            Named(new { type = "Webhook", url = badUrl, token = "stored-secret" }));
        using var arr = await client.PostAsJsonAsync("/api/arr-connections",
            Named(new { type = "Sonarr", baseUrl = badUrl, apiKey = "stored-secret" }));
        using var imported = await client.PostAsJsonAsync("/api/settings/import", new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), [],
            [new ActivityWatcherSnapshot($"Ctrl {_mark}", "Jellyfin", badUrl, true, true)],
            [new NotificationTargetSnapshot($"Ctrl {_mark}", "Webhook", badUrl, true, true, true)],
            [new ArrConnectionSnapshot($"Ctrl {_mark}", "Sonarr", badUrl, true)]));

        foreach (var refused in new[] { watcher, target, arr, imported })
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            var body = await refused.Content.ReadAsStringAsync();
            Assert.DoesNotContain("control-", body);
            Assert.DoesNotContain("secret", body);
        }

        Assert.Equal(before, await StoredAsync());
    }

    [Fact]
    public async Task Endpoints_still_accept_and_trim_outer_whitespace_around_http_urls()
    {
        using var client = Admin();
        using var created = await client.PostAsJsonAsync("/api/activity-watchers",
            Named(new { type = "Jellyfin", baseUrl = "\thttp://jellyfin:8096\r\n", apiToken = "stored-secret" }));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("http://jellyfin:8096", dto.GetProperty("baseUrl").GetString());
    }

    [Fact]
    public async Task Importing_a_provider_change_at_the_same_address_without_secret_clears_it_and_names_the_entry()
    {
        using var client = Admin();
        var watcherName = $"Watcher {_mark}";
        var targetName = $"Target {_mark}";
        var managerName = $"Manager {_mark}";
        const string watcherUrl = "http://media-provider-test:8096";
        const string targetUrl = "https://alerts-provider-test.example.com/hook";
        const string managerUrl = "http://arr-provider-test:8989";

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/activity-watchers",
            new { name = watcherName, type = "Plex", baseUrl = watcherUrl, apiToken = "plex-secret", enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/notification-targets",
            new { name = targetName, type = "Ntfy", url = targetUrl, token = "ntfy-secret", enabled = true, notifyOnReplacement = true, notifyOnFailure = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/arr-connections",
            new { name = managerName, type = "Sonarr", baseUrl = managerUrl, apiKey = "sonarr-secret", enabled = true })).StatusCode);

        using var imported = await client.PostAsJsonAsync("/api/settings/import", new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), [],
            [new ActivityWatcherSnapshot(watcherName, "Jellyfin", watcherUrl, true, true)],
            [new NotificationTargetSnapshot(targetName, "Webhook", targetUrl, true, true, true)],
            [new ArrConnectionSnapshot(managerName, "Radarr", managerUrl, true)]));

        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        var body = await imported.Content.ReadFromJsonAsync<JsonElement>();
        var cleared = body.GetProperty("secretsCleared").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal([$"{watcherName} (Jellyfin)", $"{targetName} (Webhook)", $"{managerName} (Radarr)"], cleared);

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var watcher = await db.ActivityWatchers.AsNoTracking().SingleAsync(w => w.Name == watcherName);
        Assert.Equal((ActivityWatcherType.Jellyfin, (string?)null), (watcher.Type, watcher.ApiToken));
        var target = await db.NotificationTargets.AsNoTracking().SingleAsync(t => t.Name == targetName);
        Assert.Equal((NotificationType.Webhook, (string?)null), (target.Type, target.Token));
        var manager = await db.ArrConnections.AsNoTracking().SingleAsync(c => c.Name == managerName);
        Assert.Equal((ArrConnectionType.Radarr, (string?)null), (manager.Type, manager.ApiKey));
    }

    /// <summary>Everything stored for the integrations, secrets included, so any change at all shows.</summary>
    private async Task<string> StoredAsync()
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        return JsonSerializer.Serialize(new
        {
            Watchers = await db.ActivityWatchers.AsNoTracking().OrderBy(watcher => watcher.Id).ToListAsync(),
            Targets = await db.NotificationTargets.AsNoTracking().OrderBy(target => target.Id).ToListAsync(),
            Connections = await db.ArrConnections.AsNoTracking().OrderBy(connection => connection.Id).ToListAsync()
        });
    }

    private Dictionary<string, JsonElement> Named(object fields)
    {
        var named = JsonSerializer.SerializeToElement(fields).EnumerateObject()
            .ToDictionary(field => field.Name, field => field.Value);
        named["name"] = JsonSerializer.SerializeToElement($"Integration {_mark}");
        return named;
    }

    private HttpClient Admin()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }
}
