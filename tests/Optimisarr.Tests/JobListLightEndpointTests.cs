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

    [Fact]
    public async Task A_finished_row_comes_without_its_report_and_its_details_bring_it()
    {
        var (jobId, libraryId) = await SeedAsync(JobStatus.Completed);
        using var client = Admin();

        var row = await RowAsync(client, "/api/jobs", jobId);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("verificationReportJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("ffmpegArguments").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("attemptHistoryJson").ValueKind);
        Assert.True(row.GetProperty("verificationPassed").GetBoolean());

        var full = await RowAsync(client, "/api/jobs?full=true", jobId);
        Assert.Equal(Report, full.GetProperty("verificationReportJson").GetString());

        var details = await client.GetFromJsonAsync<JsonElement>($"/api/jobs/{jobId}");
        Assert.Equal(jobId, details.GetProperty("id").GetInt32());
        Assert.Equal(Report, details.GetProperty("verificationReportJson").GetString());
        Assert.Equal("-c:v libx265", details.GetProperty("ffmpegArguments").GetString());
        Assert.Equal(libraryId, details.GetProperty("libraryId").GetInt32());
    }

    [Theory]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.ReadyToReplace)]
    [InlineData(JobStatus.Transcoding)]
    public async Task Rows_that_still_need_a_decision_or_are_running_keep_every_field(JobStatus status)
    {
        var (jobId, _) = await SeedAsync(status);
        using var client = Admin();

        var row = await RowAsync(client, "/api/jobs", jobId);

        Assert.Equal(Report, row.GetProperty("verificationReportJson").GetString());
        Assert.Equal("-c:v libx265", row.GetProperty("ffmpegArguments").GetString());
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
        await SeedAsync(JobStatus.Queued);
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

    private async Task<(int JobId, int LibraryId)> SeedAsync(JobStatus status)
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
            VerificationReportJson = Report, FfmpegArguments = "-c:v libx265",
            AttemptHistoryJson = "[]",
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return (job.Id, library.Id);
    }
}
