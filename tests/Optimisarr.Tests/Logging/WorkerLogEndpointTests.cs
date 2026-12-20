using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

/// <summary>A worker's lines are another machine's word: they reach only the job it holds, and only as text.</summary>
[Collection(TokenedApiCollection.Name)]
public sealed class WorkerLogEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api) : IAsyncLifetime
{
    private readonly string _credential = WorkerCredential.Issue();
    private readonly string _otherCredential = WorkerCredential.Issue();
    private readonly Guid _lease = Guid.NewGuid();
    private int _jobId;
    private int _libraryId;

    public async Task InitializeAsync()
    {
        using var admin = Client(AdminTokenAuthEndpointTests.TokenedApi.Token);
        var settings = (await admin.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings"))!
            .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
        settings["remoteWorkersEnabled"] = true;
        (await admin.PutAsJsonAsync("/api/settings", settings)).EnsureSuccessStatusCode();

        await InDb(async db =>
        {
            var worker = db.Workers.Add(Worker("Studio Mac", _credential)).Entity;
            db.Workers.Add(Worker("Someone else", _otherCredential));
            var library = new Library { Name = "Logs", Path = $"/media/{Guid.NewGuid():N}", MediaType = MediaType.Film };
            var job = db.Jobs.Add(new Job
            {
                Status = JobStatus.Completed, EnqueuedAt = DateTimeOffset.UtcNow.AddHours(-2),
                MediaFile = new MediaFile { Library = library, Path = library.Path + "/film.mkv", RelativePath = "film.mkv", SizeBytes = 1 }
            }).Entity;
            await db.SaveChangesAsync();
            db.JobLeases.Add(new JobLease
            {
                Id = _lease, JobId = job.Id, WorkerId = worker.Id, ExecutionAttempt = 3, State = LeaseState.Completed,
                AcquiredAt = DateTimeOffset.UtcNow.AddHours(-1), ExpiresAt = DateTimeOffset.UtcNow, EndedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            (_jobId, _libraryId) = (job.Id, library.Id);
        });
    }

    public Task DisposeAsync() => InDb(async db =>
    {
        db.JobLeases.RemoveRange(db.JobLeases.Where(lease => lease.JobId == _jobId));
        await db.SaveChangesAsync();
        db.Libraries.RemoveRange(db.Libraries.Where(library => library.Id == _libraryId));
        var mine = new[] { WorkerCredential.Fingerprint(_credential), WorkerCredential.Fingerprint(_otherCredential) };
        db.Workers.RemoveRange(db.Workers.Where(worker => mine.Contains(worker.CredentialFingerprint)));
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Lines_join_the_jobs_log_under_the_workers_name_and_attempt()
    {
        var now = DateTimeOffset.UtcNow;
        var sent = await SendAsync(new
        {
            sentAt = now,
            lines = new object[]
            {
                Line(1, "Encoding on the GPU", now.AddSeconds(-5)),
                new { sequence = 2, time = now, level = "info", kind = "command", code = "tool.finished", text = "ffmpeg exited with code 1", values = new { tool = "ffmpeg", run = "1", outcome = "completed" } }
            }
        });

        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(2, (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledged").GetInt64());
        var lines = await ReadAsync();
        Assert.Equal(("Studio Mac", 3, "worker.encode", "Encoding on the GPU"), (Text(lines[0], "source"), lines[0].GetProperty("attempt").GetInt32(), Text(lines[0], "code"), Text(lines[0], "text")));
        Assert.Equal("tool.finished", Text(lines[1], "code"));
        Assert.Equal(["run", "tool"], lines[1].GetProperty("values").EnumerateObject().Select(value => value.Name).Order());
    }

    [Fact]
    public async Task A_workers_wrong_clock_is_corrected_and_its_times_stay_within_the_claim()
    {
        var now = DateTimeOffset.UtcNow;
        var wrong = now.AddYears(-40);
        await SendAsync(new { sentAt = wrong, lines = new[] { Line(1, "ten minutes ago", wrong.AddMinutes(-10)), Line(2, "long before", wrong.AddYears(-1)), Line(3, "in the future", DateTimeOffset.MaxValue) } });

        var times = (await ReadAsync()).Select(line => line.GetProperty("time").GetDateTimeOffset()).ToList();
        Assert.InRange(times[0], now.AddMinutes(-10).AddSeconds(-1), now.AddMinutes(-10).AddSeconds(30));
        Assert.InRange(times[1], now.AddMinutes(-61), now.AddMinutes(-59));
        Assert.InRange(times[2], now, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Secrets_are_removed_including_the_workers_own_credential()
    {
        await SendAsync(new { sentAt = DateTimeOffset.UtcNow, lines = new[] { Line(1, $"sent {_credential} and token=aaaa1111bbbb", DateTimeOffset.UtcNow) } });

        var text = Text((await ReadAsync())[0], "text");
        Assert.DoesNotContain(_credential, text);
        Assert.DoesNotContain("aaaa1111bbbb", text);
    }

    [Fact]
    public async Task Only_the_worker_that_held_the_job_can_add_to_its_log()
    {
        object batch = new { sentAt = DateTimeOffset.UtcNow, lines = new[] { Line(1, "hello", DateTimeOffset.UtcNow) } };

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(batch, _otherCredential)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(batch, WorkerCredential.Issue())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(batch, AdminTokenAuthEndpointTests.TokenedApi.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(batch, lease: Guid.NewGuid())).StatusCode);
        Assert.Empty(await ReadAsync());
    }

    [Theory]
    [InlineData(-23, HttpStatusCode.OK)]
    [InlineData(-25, HttpStatusCode.Gone)]
    public async Task A_worker_has_a_day_after_its_claim_ends_to_catch_up(int endedHoursAgo, HttpStatusCode expected)
    {
        await InDb(async db =>
        {
            var lease = await db.JobLeases.SingleAsync(item => item.Id == _lease);
            lease.EndedAt = DateTimeOffset.UtcNow.AddHours(endedHoursAgo);
            lease.AcquiredAt = lease.EndedAt.Value.AddHours(-1);
            await db.SaveChangesAsync();
        });

        Assert.Equal(expected, (await SendAsync(new { sentAt = DateTimeOffset.UtcNow, lines = new[] { Line(1, "late", DateTimeOffset.UtcNow) } })).StatusCode);
    }

    [Fact]
    public async Task A_batch_that_is_too_big_or_makes_no_sense_is_refused_whole()
    {
        var now = DateTimeOffset.UtcNow;
        object[] bad =
        [
            new { sentAt = now, lines = Enumerable.Range(1, 501).Select(i => Line(i, "x", now)).ToArray() },
            new { sentAt = now, lines = Array.Empty<object>() },
            new { sentAt = now },
            new { sentAt = now, lines = new[] { Line(2, "two", now), Line(1, "one", now) } },
            new { sentAt = now, lines = new[] { new { sequence = 1, time = now, level = "loud", kind = "step", code = "x", text = "x" } } },
            new { sentAt = now, lines = new[] { new { sequence = 1, time = now, level = "info", kind = "step", code = "x" } } }
        ];
        foreach (var batch in bad) Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(batch)).StatusCode);
        Assert.Empty(await ReadAsync());
    }

    [Fact]
    public async Task Check_in_and_renewal_say_how_much_to_send()
    {
        using var worker = Client(_credential);
        await InDb(async db =>
        {
            var lease = await db.JobLeases.Include(item => item.Job).SingleAsync(item => item.Id == _lease);
            (lease.State, lease.EndedAt, lease.ExpiresAt, lease.Job!.Status) = (LeaseState.Held, null, DateTimeOffset.UtcNow.AddMinutes(1), JobStatus.Leased);
            await db.SaveChangesAsync();
        });

        var heartbeat = await worker.PostAsJsonAsync("/api/workers/heartbeat", new { freeScratchBytes = 1024, maxConcurrency = 1, protocolMinimum = 1, protocolMaximum = WorkerProtocol.Current });
        Assert.Equal("Normal", Text(await heartbeat.Content.ReadFromJsonAsync<JsonElement>(), "logLevel"));
        var renewal = await worker.PostAsJsonAsync($"/api/workers/leases/{_lease}/renew", new { });
        Assert.Equal("Normal", Text(await renewal.Content.ReadFromJsonAsync<JsonElement>(), "logLevel"));
    }

    private static object Line(long sequence, string text, DateTimeOffset time) => new { sequence, time, level = "info", kind = "step", code = "encode", text };

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();

    private static Worker Worker(string name, string credential) => new()
    {
        Name = name, OperatingSystem = "macos", ProtocolVersion = WorkerProtocol.Current, PairedAt = DateTimeOffset.UtcNow,
        CredentialFingerprint = WorkerCredential.Fingerprint(credential)
    };

    private async Task<HttpResponseMessage> SendAsync(object batch, string? credential = null, Guid? lease = null)
    {
        using var client = Client(credential ?? _credential);
        return await client.PostAsJsonAsync($"/api/workers/leases/{lease ?? _lease}/log", batch);
    }

    private async Task<List<JsonElement>> ReadAsync()
    {
        using var admin = Client(AdminTokenAuthEndpointTests.TokenedApi.Token);
        var page = await admin.GetFromJsonAsync<JsonElement>($"/api/jobs/{_jobId}/log/entries");
        return page.GetProperty("entries").EnumerateArray().Where(entry => Text(entry, "source") == "Studio Mac").ToList();
    }

    private HttpClient Client(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task InDb(Func<OptimisarrDbContext, Task> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>());
    }
}
