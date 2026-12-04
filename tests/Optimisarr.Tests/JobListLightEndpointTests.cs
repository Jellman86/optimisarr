using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// The queue previously polled every job with its verification report, several MB of uncompressed
/// JSON for large libraries, every ten seconds and on every live change. Waiting, finished and
/// cancelled rows now come without their large text fields, a row's details read them on their own,
/// and JSON responses are compressed.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class JobListLightEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    private const string Report = """{"checks":[{"name":"Decode health","outcome":"Passed","detail":"ok"}],"passed":true}""";
    private const string PerceptualSearch = """{"kind":"Image","encoder":"libaom-av1"}""";
    private const string SoundtrackSearch = """{"encoder":"libopus","baselineKbps":192}""";

    [Theory]
    [InlineData(JobStatus.Queued)]
    [InlineData(JobStatus.Completed)]
    [InlineData(JobStatus.Cancelled)]
    public async Task A_light_row_comes_without_its_large_fields_and_its_details_bring_them(JobStatus status)
    {
        await using var seeded = await SeedAsync(status);
        using var client = Admin();

        var row = await RowAsync(client, "/api/jobs", seeded.JobId);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("verificationReportJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("ffmpegArguments").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("attemptHistoryJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("perceptualSearchJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("soundtrackSearchJson").ValueKind);
        if (status == JobStatus.Completed)
            Assert.True(row.GetProperty("verificationPassed").GetBoolean());

        var full = await RowAsync(client, "/api/jobs?full=true", seeded.JobId);
        Assert.Equal(Report, full.GetProperty("verificationReportJson").GetString());

        var details = await client.GetFromJsonAsync<JsonElement>($"/api/jobs/{seeded.JobId}");
        Assert.Equal(seeded.JobId, details.GetProperty("id").GetInt32());
        Assert.Equal(Report, details.GetProperty("verificationReportJson").GetString());
        Assert.Equal("-c:v libx265", details.GetProperty("ffmpegArguments").GetString());
        Assert.Equal("[]", details.GetProperty("attemptHistoryJson").GetString());
        Assert.Equal(seeded.LibraryId, details.GetProperty("libraryId").GetInt32());
    }

    [Fact]
    public async Task Search_evidence_without_a_report_is_omitted_on_light_rows_and_returned_in_details()
    {
        await using var queued = await SeedAsync(JobStatus.Queued, includeReport: false);
        await using var active = await SeedAsync(JobStatus.Transcoding, includeReport: false);
        using var client = Admin();

        var lightRow = await RowAsync(client, "/api/jobs", queued.JobId);
        Assert.Equal(JsonValueKind.Null, lightRow.GetProperty("perceptualSearchJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, lightRow.GetProperty("soundtrackSearchJson").ValueKind);

        var activeRow = await RowAsync(client, "/api/jobs", active.JobId);
        Assert.Equal(PerceptualSearch, activeRow.GetProperty("perceptualSearchJson").GetString());
        Assert.Equal(SoundtrackSearch, activeRow.GetProperty("soundtrackSearchJson").GetString());

        var queuedFull = await RowAsync(client, "/api/jobs?full=true", queued.JobId);
        Assert.Equal(PerceptualSearch, queuedFull.GetProperty("perceptualSearchJson").GetString());
        Assert.Equal(SoundtrackSearch, queuedFull.GetProperty("soundtrackSearchJson").GetString());

        var queuedDetails = await client.GetFromJsonAsync<JsonElement>($"/api/jobs/{queued.JobId}");
        Assert.Equal(PerceptualSearch, queuedDetails.GetProperty("perceptualSearchJson").GetString());
        Assert.Equal(SoundtrackSearch, queuedDetails.GetProperty("soundtrackSearchJson").GetString());
    }

    [Theory]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.ReadyToReplace)]
    [InlineData(JobStatus.Transcoding)]
    public async Task Rows_that_still_need_a_decision_or_are_running_keep_every_field(JobStatus status)
    {
        await using var seeded = await SeedAsync(status);
        using var client = Admin();

        var row = await RowAsync(client, "/api/jobs", seeded.JobId);

        Assert.Equal(Report, row.GetProperty("verificationReportJson").GetString());
        Assert.Equal("-c:v libx265", row.GetProperty("ffmpegArguments").GetString());
        Assert.Equal("[]", row.GetProperty("attemptHistoryJson").GetString());
    }

    [Fact]
    public async Task A_job_that_does_not_exist_is_not_found()
    {
        using var client = Admin();

        using var response = await client.GetAsync("/api/jobs/987654");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task The_list_is_compressed_for_a_browser_that_accepts_it()
    {
        await using var seeded = await SeedAsync(JobStatus.Queued);
        using var client = Admin();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/jobs");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
    }

    private static async Task<JsonElement> RowAsync(HttpClient client, string url, int jobId) =>
        (await client.GetFromJsonAsync<JsonElement>(url))
            .EnumerateArray().Single(job => job.GetProperty("id").GetInt32() == jobId);

    private HttpClient Admin()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }

    private async Task<SeededJob> SeedAsync(JobStatus status, bool includeReport = true)
    {
        var root = Path.Combine(api.LibraryDirectory, "light-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "film.mkv");
        await File.WriteAllBytesAsync(source, new byte[16]);
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = new Library { Name = "Light " + Guid.NewGuid().ToString("N"), Path = root, AutoEnqueueEnabled = false };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        var file = new MediaFile
        {
            LibraryId = library.Id, Path = source, RelativePath = "film.mkv", SizeBytes = 16,
            ModifiedAt = DateTimeOffset.UtcNow, Status = MediaFileStatus.Probed, MediaKind = MediaKind.Video,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();
        var job = new Job
        {
            MediaFileId = file.Id, LibraryId = library.Id, Status = status, Type = JobType.Normal,
            VerificationPassed = status is JobStatus.Completed or JobStatus.ReadyToReplace,
            VerificationReportJson = includeReport ? Report : null, FfmpegArguments = "-c:v libx265",
            AttemptHistoryJson = "[]",
            PerceptualSearchJson = PerceptualSearch,
            SoundtrackSearchJson = SoundtrackSearch,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return new SeededJob(api, job.Id, file.Id, library.Id, root);
    }

    private sealed class SeededJob(
        AdminTokenAuthEndpointTests.TokenedApi api,
        int jobId,
        int mediaFileId,
        int libraryId,
        string root) : IAsyncDisposable
    {
        public int JobId => jobId;
        public int LibraryId => libraryId;

        public async ValueTask DisposeAsync()
        {
            using var scope = api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            if (await db.Jobs.FindAsync(jobId) is { } job)
                db.Jobs.Remove(job);
            if (await db.MediaFiles.FindAsync(mediaFileId) is { } file)
                db.MediaFiles.Remove(file);
            if (await db.Libraries.FindAsync(libraryId) is { } library)
                db.Libraries.Remove(library);
            await db.SaveChangesAsync();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
