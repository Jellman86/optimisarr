using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Optimisarr.Api.Logging;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

[Collection(TokenedApiCollection.Name)]
public sealed class LoggingEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api) : IAsyncLifetime
{
    private const string Settings = "/api/settings/logging";

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>The server is shared, and other tests in the collection count its libraries and jobs.</summary>
    public async Task DisposeAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        db.Libraries.RemoveRange(db.Libraries.Where(library => library.Name == "logtests"));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Settings_start_at_their_defaults_and_keep_what_is_saved()
    {
        using var client = Admin(api);
        var before = await client.GetFromJsonAsync<JsonElement>(Settings);
        Assert.Equal("Normal", before.GetProperty("level").GetProperty("value").GetString());
        Assert.Equal("OPTIMISARR_LOG_DIR", before.GetProperty("folder").GetProperty("variable").GetString());
        try
        {
            var saved = await (await client.PutAsJsonAsync(Settings, new { level = "verbose", keepDays = 0 })).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(("Verbose", "Saved"), (saved.GetProperty("level").GetProperty("value").GetString(), saved.GetProperty("level").GetProperty("source").GetString()));
            Assert.Equal(0, saved.GetProperty("keepDays").GetProperty("value").GetInt32());
            Assert.Equal(500, saved.GetProperty("maxMegabytes").GetProperty("value").GetInt32());
        }
        finally { await client.PutAsJsonAsync(Settings, new { level = "Normal", keepDays = 90 }); }
    }

    [Theory]
    [InlineData("""{"level":"Loud"}""", "settings.logging.levelInvalid")]
    [InlineData("""{"keepDays":-1}""", "settings.logging.keepDaysInvalid")]
    [InlineData("""{"maxMegabytes":49}""", "settings.logging.maxMegabytesInvalid")]
    [InlineData("""{"folder":"logs"}""", "settings.logging.folderNotAbsolute")]
    public async Task Unusable_values_are_refused(string body, string code)
    {
        using var client = Admin(api);
        var response = await client.PutAsync(Settings, new StringContent(body, MediaTypeHeaderValue.Parse("application/json")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_setting_held_by_a_variable_cannot_be_changed_here()
    {
        using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<LoggingEnvironment>();
            services.AddSingleton(new LoggingEnvironment("verbose", null, "thirty", null));
        }));
        using var client = Admin(host);

        var settings = await client.GetFromJsonAsync<JsonElement>(Settings);
        Assert.Equal("Environment", settings.GetProperty("level").GetProperty("source").GetString());
        Assert.True(settings.GetProperty("keepDays").GetProperty("variableInvalid").GetBoolean());

        var refused = await client.PutAsJsonAsync(Settings, new { level = "Normal", keepDays = 30 });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var error = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("settings.logging.setByEnvironment", error.GetProperty("code").GetString());
        Assert.Equal("OPTIMISARR_LOG_LEVEL", error.GetProperty("args").GetProperty("variable").GetString());
        Assert.Equal(90, (await client.GetFromJsonAsync<JsonElement>(Settings)).GetProperty("keepDays").GetProperty("value").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(Settings, new { level = "Verbose" })).StatusCode);
    }

    [Fact]
    public async Task A_jobs_log_can_be_read_paged_searched_filtered_and_shared_without_names()
    {
        using var client = Admin(api);
        var job = await AddJobAsync(JobStatus.Completed, "Holiday Film (2019).mkv");
        Say(job.Id, "Reading /media/logtests/Holiday Film (2019).mkv");
        Say(job.Id, "ffprobe said <b>no</b>", JobLogLevel.Error);

        var text = await client.GetStringAsync($"/api/jobs/{job.Id}/log");
        Assert.Contains("Reading /media/logtests/Holiday Film (2019).mkv", text);
        Assert.Contains("ERROR", text);

        var page = await EntriesAsync(client, job.Id, "?limit=1");
        Assert.Equal(("Available", true, 1), (page.GetProperty("state").GetString(), page.GetProperty("hasEarlier").GetBoolean(), page.GetProperty("problems").GetInt32()));
        Assert.Equal("ffprobe said <b>no</b>", Texts(page).Single());
        var earlier = await EntriesAsync(client, job.Id, $"?limit=500&before={Uri.EscapeDataString(page.GetProperty("start").GetString()!)}");
        Assert.Contains("Reading /media/logtests/Holiday Film (2019).mkv", Texts(earlier));

        var after = Uri.EscapeDataString(page.GetProperty("end").GetString()!);
        Assert.Empty(Texts(await EntriesAsync(client, job.Id, $"?after={after}")));
        Say(job.Id, "One more");
        Assert.Equal(["One more"], Texts(await EntriesAsync(client, job.Id, $"?after={after}")));

        Assert.Equal(["ffprobe said <b>no</b>"], Texts(await EntriesAsync(client, job.Id, "?problems=true")));
        Assert.Equal(["One more"], Texts(await EntriesAsync(client, job.Id, "?q=one%20MORE")));
        Assert.Empty(Texts(await EntriesAsync(client, job.Id, "?limit=0")));

        var shared = await client.GetStringAsync($"/api/jobs/{job.Id}/log?hideNames=true");
        Assert.DoesNotContain("Holiday", shared);
        Assert.DoesNotContain("logtests", shared);

        var json = await client.GetAsync($"/api/jobs/{job.Id}/log?format=json&q=more");
        Assert.Equal("application/x-ndjson", json.Content.Headers.ContentType?.MediaType);
        Assert.True(JobLogFormat.TryParse((await json.Content.ReadAsStringAsync()).Trim(), out var entry) && entry!.Text == "One more");
    }

    [Fact]
    public async Task A_job_without_a_file_says_why()
    {
        using var client = Admin(api);
        var started = api.Services.GetRequiredService<LogHousekeeping>().StartedAt!.Value;
        var store = api.Services.GetRequiredService<JobLogStore>();

        var kept = await AddJobAsync(JobStatus.Failed, "kept.mkv", started.AddDays(-2), "old ffmpeg output for kept.mkv");
        var old = await AddJobAsync(JobStatus.Completed, "old.mkv", started.AddDays(-2));
        var removed = await AddJobAsync(JobStatus.Completed, "removed.mkv");
        var waiting = await AddJobAsync(JobStatus.Queued, "waiting.mkv");
        await store.FlushAsync(TimeSpan.FromSeconds(10));
        await store.DeleteAsync([kept.Id, old.Id, removed.Id, waiting.Id], default);

        var earlier = await EntriesAsync(client, kept.Id, "");
        Assert.Equal(("Earlier", "old ffmpeg output for kept.mkv"), (earlier.GetProperty("state").GetString(), earlier.GetProperty("earlierText").GetString()));
        Assert.Equal("old ffmpeg output for kept.mkv", await client.GetStringAsync($"/api/jobs/{kept.Id}/log"));
        Assert.DoesNotContain("kept.mkv", await client.GetStringAsync($"/api/jobs/{kept.Id}/log?hideNames=true"));
        Assert.Equal("BeforeLogs", (await EntriesAsync(client, old.Id, "")).GetProperty("state").GetString());
        Assert.Equal("Removed", (await EntriesAsync(client, removed.Id, "")).GetProperty("state").GetString());
        Assert.Equal("Empty", (await EntriesAsync(client, waiting.Id, "")).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/jobs/{removed.Id}/log")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/jobs/987654/log/entries")).StatusCode);
    }

    [Fact]
    public async Task The_server_log_holds_what_is_not_about_a_job_and_logs_need_the_admin_token()
    {
        using var client = Admin(api);
        var marker = "marker " + Guid.NewGuid().ToString("N");
        api.Services.GetRequiredService<JobLogStore>().AppendServer(
            new(DateTimeOffset.UtcNow, 0, "Scanner", JobLogLevel.Info, JobLogKind.Step, "server.Information", marker));

        Assert.Equal([marker], Texts(await client.GetFromJsonAsync<JsonElement>($"/api/logs/server/entries?q={Uri.EscapeDataString(marker)}")));
        Assert.Contains(marker, await client.GetStringAsync("/api/logs/server"));
        using var anonymous = api.CreateClient();
        foreach (var path in new[] { "/api/logs/server", "/api/jobs/1/log", Settings })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
    }

    private static HttpClient Admin(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }

    private void Say(int jobId, string text, JobLogLevel level = JobLogLevel.Info) => api.Services.GetRequiredService<JobLogStore>().Append(jobId,
        new(DateTimeOffset.UtcNow, JobLogStore.CurrentAttempt, "Server", level, JobLogKind.Step, "test", text));

    private static Task<JsonElement> EntriesAsync(HttpClient client, int jobId, string query) =>
        client.GetFromJsonAsync<JsonElement>($"/api/jobs/{jobId}/log/entries{query}");

    private static string[] Texts(JsonElement page) =>
        page.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("text").GetString()!).ToArray();

    private async Task<Job> AddJobAsync(JobStatus status, string name, DateTimeOffset? enqueuedAt = null, string? processLog = null)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = await db.Libraries.FirstOrDefaultAsync(item => item.Path == "/media/logtests")
            ?? db.Libraries.Add(new Library { Name = "logtests", Path = "/media/logtests", MediaType = MediaType.Film }).Entity;
        var folder = Guid.NewGuid().ToString("N");
        var job = db.Jobs.Add(new Job
        {
            Status = status, EnqueuedAt = enqueuedAt ?? DateTimeOffset.UtcNow, ProcessLog = processLog,
            MediaFile = new MediaFile { Library = library, Path = $"/media/logtests/{name}", RelativePath = name + folder, SizeBytes = 1 }
        }).Entity;
        await db.SaveChangesAsync();
        return job;
    }
}
