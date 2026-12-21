using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// The stills shown behind a running job. Each is read from the source once, however many people
/// are watching, and a file that cannot give one is left alone for a while.
/// </summary>
public sealed class FilmFrameTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-frames-").FullName;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public FilmFrameTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddDbContext<OptimisarrDbContext>(options => options.UseSqlite(_connection))
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Database.Migrate();
    }

    [Fact]
    public async Task A_frame_is_read_once_and_then_served_from_memory_to_everyone()
    {
        if (OperatingSystem.IsWindows()) return;
        var mediaId = await SeedAsync(MediaKind.Video, 1200);
        var service = Service(FakeFfmpeg("printf '\\377\\330\\377frame'"));

        var frames = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => service.GetFrameAsync(mediaId, 4, CancellationToken.None)));

        Assert.All(frames, frame => Assert.Equal("image/jpeg", frame!.Value.ContentType));
        Assert.Contains("540.000", Assert.Single(Runs()));

        await service.GetFrameAsync(mediaId, 5, CancellationToken.None);
        Assert.Equal(2, Runs().Length);
    }

    [Fact]
    public async Task A_file_that_gives_no_frame_there_is_not_tried_again_straight_away()
    {
        if (OperatingSystem.IsWindows()) return;
        var mediaId = await SeedAsync(MediaKind.Video, 1200);
        var service = Service(FakeFfmpeg("exit 1"));

        Assert.Null(await service.GetFrameAsync(mediaId, 4, CancellationToken.None));
        Assert.Null(await service.GetFrameAsync(mediaId, 4, CancellationToken.None));
        Assert.Single(Runs());

        // Another point in the film may still work.
        Assert.Null(await service.GetFrameAsync(mediaId, 5, CancellationToken.None));
        Assert.Equal(2, Runs().Length);
    }

    [Theory]
    [InlineData(MediaKind.Audio, 1200.0, 4)]
    [InlineData(MediaKind.Image, 1200.0, 4)]
    [InlineData(MediaKind.Video, null, 4)]
    [InlineData(MediaKind.Video, 1200.0, 10)]
    public async Task Only_a_probed_film_has_frames(MediaKind kind, double? duration, int step)
    {
        if (OperatingSystem.IsWindows()) return;
        var mediaId = await SeedAsync(kind, duration);

        Assert.Null(await Service(FakeFfmpeg("exit 1")).GetFrameAsync(mediaId, step, CancellationToken.None));
        Assert.Empty(Runs());
    }

    private ArtworkService Service(string ffmpeg) =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), new NoHttp(), new TranscodeOptions(ffmpeg));

    private string[] Runs()
    {
        var log = Path.Combine(_root, "runs");
        return File.Exists(log) ? File.ReadAllLines(log) : [];
    }

    private string FakeFfmpeg(string body)
    {
        var path = Path.Combine(_root, "ffmpeg");
        File.WriteAllText(path, $"#!/bin/sh\necho \"$*\" >> '{Path.Combine(_root, "runs")}'\n{body}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    private async Task<int> SeedAsync(MediaKind kind, double? duration)
    {
        var path = Path.Combine(_root, "Film.mkv");
        await File.WriteAllTextAsync(path, "film");
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var media = new MediaFile { Path = path, RelativePath = "Film.mkv", SizeBytes = 4, MediaKind = kind, DurationSeconds = duration };
        db.MediaFiles.Add(media);
        await db.SaveChangesAsync();
        return media.Id;
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Frames never use the network.");
    }
}
