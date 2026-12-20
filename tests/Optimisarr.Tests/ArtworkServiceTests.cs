using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Activity;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// Verifies poster/thumbnail caching, single-flight Radarr/Sonarr library fetches, and safe
/// downscaling of oversized upstream artwork.
/// </summary>
public sealed class ArtworkServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-artwork-").FullName;
    private readonly SqliteConnection _connection = new("DataSource=:memory:;Foreign Keys=True");
    private readonly ServiceProvider _services;

    public ArtworkServiceTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddDbContext<OptimisarrDbContext>(options => options.UseSqlite(_connection))
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Database.Migrate();
    }

    [Fact]
    public async Task Concurrent_cold_poster_requests_fetch_the_arr_library_list_only_once()
    {
        var mediaIds = await SeedRadarrFilmsAsync(6);
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listJson = "[" + string.Join(",", Enumerable.Range(1, 6).Select(i =>
            $$"""{"title":"Film {{i}}","year":202{{i}},"images":[{"coverType":"poster","url":"/MediaCover/{{i}}/poster.jpg"}]}""")) + "]";

        var handler = new CountingArtworkHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v3/movie")
            {
                listStarted.TrySetResult();
                await releaseList.Task;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(listJson, Encoding.UTF8, "application/json")
                };
            }

            return ImageResponse(SmallJpeg());
        });

        using var service = CreateService(handler, "unused");
        var tasks = mediaIds.Select(id => service.GetThumbnailAsync(id, CancellationToken.None)).ToArray();

        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Give sibling tasks a brief moment to queue on the single-flight Arr list semaphore.
        await Task.Delay(50);
        releaseList.TrySetResult();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.NotNull(result));
        Assert.Equal(1, handler.Count("/api/v3/movie"));
        Assert.Equal(6, mediaIds.Count);
    }

    [Fact]
    public async Task Shared_show_poster_url_is_fetched_once_and_reused_for_every_episode()
    {
        var episodeIds = await SeedSonarrEpisodesAsync("Example Show", 4);
        var seriesJson = """[{"title":"Example Show","year":2024,"images":[{"coverType":"poster","url":"/MediaCover/10/poster.jpg"}]}]""";
        var poster = SmallJpeg();

        var handler = new CountingArtworkHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v3/series")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(seriesJson, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(ImageResponse(poster));
        });

        using var service = CreateService(handler, "unused");
        var firstPass = await Task.WhenAll(episodeIds.Select(id => service.GetThumbnailAsync(id, CancellationToken.None)));
        var secondPass = await service.GetThumbnailAsync(episodeIds[0], CancellationToken.None);

        Assert.All(firstPass, result =>
        {
            Assert.NotNull(result);
            Assert.Equal(poster, result!.Value.Bytes);
        });
        Assert.NotNull(secondPass);
        Assert.Equal(poster, secondPass!.Value.Bytes);
        Assert.Equal(1, handler.Count("/api/v3/series"));
        Assert.Equal(1, handler.Count("/MediaCover/10/poster.jpg"));
    }

    [Fact]
    public async Task Oversized_poster_is_downscaled_when_ffmpeg_succeeds_and_small_posters_skip_ffmpeg()
    {
        if (OperatingSystem.IsWindows()) return;

        var mediaIds = await SeedRadarrFilmsAsync(2);
        var listJson = """
            [
              {"title":"Film 1","year":2021,"images":[{"coverType":"poster","url":"/MediaCover/1/large.jpg"}]},
              {"title":"Film 2","year":2022,"images":[{"coverType":"poster","url":"/MediaCover/2/small.jpg"}]}
            ]
            """;
        var largePoster = OversizedJpeg(128 * 1024);
        var smallPoster = SmallJpeg();
        var compactDownscaled = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0xFF, 0xD9 };

        var handler = new CountingArtworkHandler(request => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/v3/movie" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(listJson, Encoding.UTF8, "application/json")
            },
            "/MediaCover/1/large.jpg" => ImageResponse(largePoster),
            _ => ImageResponse(smallPoster),
        }));

        var fakeFfmpeg = FakeFfmpeg("cat > /dev/null\nprintf '\\377\\330\\377\\340\\001\\002\\003\\377\\331'");
        using var service = CreateService(handler, fakeFfmpeg);

        var largeResult = await service.GetThumbnailAsync(mediaIds[0], CancellationToken.None);
        var largeCached = await service.GetThumbnailAsync(mediaIds[0], CancellationToken.None);
        var smallResult = await service.GetThumbnailAsync(mediaIds[1], CancellationToken.None);

        Assert.NotNull(largeResult);
        Assert.Equal("image/jpeg", largeResult!.Value.ContentType);
        Assert.Equal(compactDownscaled, largeResult.Value.Bytes);
        Assert.Equal(compactDownscaled, largeCached!.Value.Bytes);

        Assert.NotNull(smallResult);
        Assert.Equal(smallPoster, smallResult!.Value.Bytes);

        // Downscaling ran exactly once (for the oversized poster), never for the cached repeat or small poster.
        Assert.Single(Runs());
        Assert.Equal(1, handler.Count("/MediaCover/1/large.jpg"));
    }

    [Fact]
    public async Task Oversized_poster_falls_back_to_original_bytes_when_ffmpeg_fails()
    {
        var mediaIds = await SeedRadarrFilmsAsync(1);
        var listJson = """[{"title":"Film 1","year":2021,"images":[{"coverType":"poster","url":"/MediaCover/1/large.jpg"}]}]""";
        var largePoster = OversizedJpeg(96 * 1024);

        var handler = new CountingArtworkHandler(request => Task.FromResult(request.RequestUri!.AbsolutePath == "/api/v3/movie"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(listJson, Encoding.UTF8, "application/json") }
            : ImageResponse(largePoster)));

        using var service = CreateService(handler, Path.Combine(_root, "missing-ffmpeg"));
        var result = await service.GetThumbnailAsync(mediaIds[0], CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("image/jpeg", result!.Value.ContentType);
        Assert.Equal(largePoster, result.Value.Bytes);
    }

    [Fact]
    public async Task Playback_artwork_is_served_from_memory_across_repeated_requests()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex",
                Type = ActivityWatcherType.Plex,
                BaseUrl = "http://plex:32400",
                ApiToken = "tok",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        const string sessions = """
            <MediaContainer size="1">
              <Video type="episode" title="Pilot" grandparentTitle="Example Show" grandparentThumb="/library/metadata/1/thumb/2">
                <Player title="Living Room TV" state="playing" />
              </Video>
            </MediaContainer>
            """;

        var poster = SmallJpeg();
        var handler = new CountingArtworkHandler(request => Task.FromResult(request.RequestUri!.AbsolutePath == "/status/sessions"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sessions, Encoding.UTF8, "application/xml") }
            : ImageResponse(poster)));

        var factory = new StubHttpClientFactory(handler);
        var monitor = new ActivityMonitor(_services.GetRequiredService<IServiceScopeFactory>(), factory,
            TimeProvider.System, NullLogger<ActivityMonitor>.Instance);
        using var service = new ArtworkService(_services.GetRequiredService<IServiceScopeFactory>(), factory, new TranscodeOptions("unused"));

        var hold = Assert.Single((await monitor.GetActivityAsync(CancellationToken.None)).Holds);
        var key = hold.Session.Artwork!.ProxyKey(hold.WatcherId!.Value);

        var first = await service.GetPlaybackAsync(key, monitor, CancellationToken.None);
        var second = await service.GetPlaybackAsync(key, monitor, CancellationToken.None);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(poster, first!.Value.Bytes);
        Assert.Equal(poster, second!.Value.Bytes);
        Assert.Equal(1, handler.Count("/library/metadata/1/thumb/2"));
    }

    [Fact]
    public async Task Audio_cover_art_extraction_is_cached_in_memory_between_requests()
    {
        if (OperatingSystem.IsWindows()) return;

        var trackPath = Path.Combine(_root, "track.flac");
        await File.WriteAllTextAsync(trackPath, "audio");
        int mediaId;
        await using (var scope = _services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var media = new MediaFile
            {
                Path = trackPath,
                RelativePath = "track.flac",
                SizeBytes = 5,
                ModifiedAt = DateTimeOffset.UtcNow,
                MediaKind = MediaKind.Audio
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();
            mediaId = media.Id;
        }

        var fakeFfmpeg = FakeFfmpeg("printf '\\377\\330\\377cover'");
        using var service = CreateService(new CountingArtworkHandler(_ => throw new InvalidOperationException("No HTTP")), fakeFfmpeg);

        var first = await service.GetThumbnailAsync(mediaId, CancellationToken.None);
        var second = await service.GetThumbnailAsync(mediaId, CancellationToken.None);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal("image/jpeg", first!.Value.ContentType);
        Assert.Equal(first.Value.Bytes, second!.Value.Bytes);
        Assert.Single(Runs());
    }

    private ArtworkService CreateService(HttpMessageHandler handler, string ffmpeg) =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), new StubHttpClientFactory(handler), new TranscodeOptions(ffmpeg));

    private async Task<List<int>> SeedRadarrFilmsAsync(int count)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = new Data.Library { Name = "Films", Path = "/media/films", MediaType = MediaType.Film };
        db.Libraries.Add(library);
        db.ArrConnections.Add(new ArrConnection
        {
            Name = "Radarr",
            Type = ArrConnectionType.Radarr,
            BaseUrl = "http://radarr:7878",
            ApiKey = "radarr-key",
            Enabled = true
        });
        await db.SaveChangesAsync();

        var ids = new List<int>(count);
        for (var i = 1; i <= count; i++)
        {
            var file = new MediaFile
            {
                LibraryId = library.Id,
                Path = $"/media/films/Film {i} (202{i})/Film {i} (202{i}).mkv",
                RelativePath = $"Film {i} (202{i})/Film {i} (202{i}).mkv",
                SizeBytes = 1024,
                MediaKind = MediaKind.Video
            };
            db.MediaFiles.Add(file);
            await db.SaveChangesAsync();
            ids.Add(file.Id);
        }

        return ids;
    }

    private async Task<List<int>> SeedSonarrEpisodesAsync(string show, int count)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = new Data.Library { Name = "TV", Path = "/media/tv", MediaType = MediaType.Tv };
        db.Libraries.Add(library);
        db.ArrConnections.Add(new ArrConnection
        {
            Name = "Sonarr",
            Type = ArrConnectionType.Sonarr,
            BaseUrl = "http://sonarr:8989",
            ApiKey = "sonarr-key",
            Enabled = true
        });
        await db.SaveChangesAsync();

        var ids = new List<int>(count);
        for (var i = 1; i <= count; i++)
        {
            var file = new MediaFile
            {
                LibraryId = library.Id,
                Path = $"/media/tv/{show}/Season 01/{show} - S01E0{i}.mkv",
                RelativePath = $"{show}/Season 01/{show} - S01E0{i}.mkv",
                SizeBytes = 1024,
                MediaKind = MediaKind.Video
            };
            db.MediaFiles.Add(file);
            await db.SaveChangesAsync();
            ids.Add(file.Id);
        }

        return ids;
    }

    private static HttpResponseMessage ImageResponse(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static byte[] SmallJpeg() => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9];

    private static byte[] OversizedJpeg(int size)
    {
        var bytes = new byte[size];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        bytes[3] = 0xE0;
        bytes[^2] = 0xFF;
        bytes[^1] = 0xD9;
        return bytes;
    }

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

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class CountingArtworkHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);

        public int Count(string absolutePath) => _counts.GetValueOrDefault(absolutePath);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _counts.AddOrUpdate(request.RequestUri!.AbsolutePath, 1, (_, count) => count + 1);
            return respond(request);
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
