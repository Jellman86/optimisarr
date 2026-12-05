using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Optimisarr.Api.Library;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class LibraryInventoryServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-inv-").FullName;

    public LibraryInventoryServiceTests()
    {
        // A shared in-memory SQLite database that lives as long as the connection.
        // Foreign Keys=True enforces the cascade delete from Library to MediaFile.
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task Scan_associates_discovered_files_with_their_library_and_is_idempotent()
    {
        WriteMediaFile("Show/S01E01.mkv");
        WriteMediaFile("Show/S01E02.mkv");

        var library = await CreateLibraryAsync();

        var first = await ScanAsync(library);
        Assert.Equal(2, first.Discovered);
        Assert.Equal(2, first.Added);
        Assert.Equal(0, first.Updated);

        await using (var db = new OptimisarrDbContext(_options))
        {
            var files = await db.MediaFiles.ToListAsync();
            Assert.Equal(2, files.Count);
            Assert.All(files, file => Assert.Equal((int?)library.Id, file.LibraryId));
        }

        // Re-scanning an unchanged library must not add or update anything.
        var second = await ScanAsync(library);
        Assert.Equal(2, second.Discovered);
        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Updated);
    }

    [PosixFact]
    public async Task Probe_refuses_a_previously_scanned_file_after_its_parent_becomes_a_link()
    {
        var original = WriteMediaFile("folder/movie.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);
        var folder = Path.GetDirectoryName(original)!;
        var moved = Path.Combine(_root, "moved");
        Directory.Move(folder, moved);
        Directory.CreateSymbolicLink(folder, moved);
        await using var db = new OptimisarrDbContext(_options);
        var media = await db.MediaFiles.SingleAsync();
        var probe = new RefusingProbe();
        var service = new LibraryInventoryService(db, new LibraryScanner(), probe, new ImageMarkerService());

        var result = await service.ProbeAsync(media.Id, CancellationToken.None);

        Assert.False(probe.Called);
        Assert.Equal(MediaFileStatus.ProbeFailed, result!.Status);
        Assert.Contains("link", result.ProbeError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("content", File.ReadAllText(Path.Combine(moved, "movie.mkv")));
        Assert.Single(await db.MediaFiles.ToListAsync());
    }

    [PosixFact]
    public async Task Rescan_keeps_inventory_and_jobs_for_broken_links_but_prunes_truly_vanished_directories()
    {
        var linkedLeaf = WriteMediaFile("leaf.mkv");
        var linkedParent = WriteMediaFile("linked/movie.mkv");
        var vanished = WriteMediaFile("vanished/movie.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var files = await db.MediaFiles.ToListAsync();
            db.Jobs.AddRange(files.Select(file => new Job { MediaFileId = file.Id, Status = JobStatus.Queued }));
            await db.SaveChangesAsync();
        }
        File.Delete(linkedLeaf);
        File.CreateSymbolicLink(linkedLeaf, Path.Combine(_root, "absent.mkv"));
        Directory.Delete(Path.GetDirectoryName(linkedParent)!, recursive: true);
        Directory.CreateSymbolicLink(Path.GetDirectoryName(linkedParent)!, Path.Combine(_root, "absent-directory"));
        Directory.Delete(Path.GetDirectoryName(vanished)!, recursive: true);

        var result = await ScanAsync(library);

        Assert.Equal(1, result.Removed);
        await using var read = new OptimisarrDbContext(_options);
        Assert.Equal(2, await read.MediaFiles.CountAsync());
        Assert.Equal(2, await read.Jobs.CountAsync());
        Assert.Contains(await read.MediaFiles.ToListAsync(), file => file.Path == linkedLeaf);
        Assert.Contains(await read.MediaFiles.ToListAsync(), file => file.Path == linkedParent);
        Assert.Equal(0, (await ScanAsync(library)).Removed);
    }

    private sealed class RefusingProbe : IMediaProbeService
    {
        public bool Called { get; private set; }
        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken)
        {
            Called = true;
            return Task.FromResult(MediaProbeResult.Failure("Test probe must not be called for a linked source."));
        }
    }

    [Fact]
    public async Task Deleting_a_library_cascades_to_its_media_files()
    {
        WriteMediaFile("Movie.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        await using (var db = new OptimisarrDbContext(_options))
        {
            db.Libraries.Remove(await db.Libraries.SingleAsync());
            await db.SaveChangesAsync();
        }

        await using (var db = new OptimisarrDbContext(_options))
        {
            Assert.Empty(db.MediaFiles);
        }
    }

    [Fact]
    public async Task Scan_removes_a_row_whose_file_has_vanished_and_cascades_its_jobs()
    {
        WriteMediaFile("Show/S01E01 WEBDL-1080p.mkv");
        WriteMediaFile("Show/S01E02.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        // A queued/failed job exists for the file (as job 3328 did for the renamed Godzilla file).
        int vanishedId;
        await using (var db = new OptimisarrDbContext(_options))
        {
            var media = await db.MediaFiles.SingleAsync(f => f.Path.Contains("S01E01"));
            vanishedId = media.Id;
            db.Jobs.Add(new Job { MediaFileId = media.Id, Status = JobStatus.Failed });
            await db.SaveChangesAsync();
        }

        // Radarr/Sonarr upgraded the release and renamed the file, so the old path is now dangling.
        File.Delete(Path.Combine(_root, "Show", "S01E01 WEBDL-1080p.mkv"));

        var summary = await ScanAsync(library);

        Assert.Equal(1, summary.Removed);
        await using (var db = new OptimisarrDbContext(_options))
        {
            Assert.Null(await db.MediaFiles.FindAsync(vanishedId));   // stale row gone
            Assert.Empty(db.Jobs);                                    // its job cascaded away
            Assert.Single(db.MediaFiles);                             // the surviving file remains
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_empty_or_missing_library_mount_keeps_inventory_and_jobs(bool removeMountPoint)
    {
        var source = WriteMediaFile("movie.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var file = await db.MediaFiles.SingleAsync();
            db.Jobs.AddRange(new Job { MediaFileId = file.Id, Status = JobStatus.Queued },
                new Job { MediaFileId = file.Id, Status = JobStatus.Failed });
            await db.SaveChangesAsync();
        }

        File.Delete(source);
        if (removeMountPoint) Directory.Delete(_root);

        var summary = await ScanAsync(library);

        Assert.Equal(0, summary.Removed);
        Assert.Equal([_root], summary.UnavailableFolders);
        await using var read = new OptimisarrDbContext(_options);
        Assert.Single(await read.MediaFiles.ToListAsync());
        Assert.Equal(2, await read.Jobs.CountAsync());
    }

    [Fact]
    public async Task A_scan_keeps_missing_files_under_an_empty_subfolder_and_prunes_other_vanished_files()
    {
        var unavailable = WriteMediaFile("share/Show/episode.mkv");
        var vanished = WriteMediaFile("local/old.mkv");
        WriteMediaFile("local/new.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        Directory.Delete(Path.GetDirectoryName(unavailable)!, recursive: true);
        File.Delete(vanished);

        var summary = await ScanAsync(library);

        Assert.Equal(1, summary.Removed);
        Assert.Equal([Path.Combine(_root, "share")], summary.UnavailableFolders);
        await using var read = new OptimisarrDbContext(_options);
        Assert.Contains(await read.MediaFiles.ToListAsync(), file => file.Path == unavailable);
        Assert.DoesNotContain(await read.MediaFiles.ToListAsync(), file => file.Path == vanished);
    }

    [Fact]
    public async Task A_scan_keeps_missing_rows_if_the_mount_empties_while_looking_up_replacement_history()
    {
        var vanished = WriteMediaFile("old.mkv");
        var surviving = WriteMediaFile("still-there.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);
        File.Delete(vanished);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>(_options)
            .AddInterceptors(new BeforeReadingReplacementHistory(() => File.Delete(surviving))).Options;
        await using var db = new OptimisarrDbContext(options);
        var service = new LibraryInventoryService(db, new LibraryScanner(), new MediaProbeService(), new ImageMarkerService());

        var summary = await service.ScanAsync(library, CancellationToken.None);

        Assert.False(File.Exists(surviving));
        Assert.Equal(0, summary.Removed);
        Assert.Equal([_root], summary.UnavailableFolders);
        Assert.Equal(2, await db.MediaFiles.CountAsync());
    }

    private sealed class BeforeReadingReplacementHistory(Action onRead) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"Replacements\"", StringComparison.Ordinal))
                onRead();
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Scan_keeps_a_vanished_row_that_has_replacement_history()
    {
        WriteMediaFile("Movie.mkv");
        WriteMediaFile("Other.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        int mediaId;
        await using (var db = new OptimisarrDbContext(_options))
        {
            var media = await db.MediaFiles.SingleAsync(file => file.RelativePath == "Movie.mkv");
            mediaId = media.Id;
            var job = new Job { MediaFileId = mediaId, Status = JobStatus.Completed };
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            db.Replacements.Add(new Replacement
            {
                JobId = job.Id,
                MediaFileId = mediaId,
                OriginalPath = media.Path,
                QuarantinePath = "/trash/movie.mkv",
                FinalPath = media.Path,
                OriginalSizeBytes = 10,
                NewSizeBytes = 5,
                Status = ReplacementStatus.Replaced
            });
            await db.SaveChangesAsync();
        }

        File.Delete(Path.Combine(_root, "Movie.mkv"));

        var summary = await ScanAsync(library);

        // The file is gone, but its rollback history must survive — so the row is kept, not pruned.
        Assert.Equal(0, summary.Removed);
        await using (var db = new OptimisarrDbContext(_options))
        {
            Assert.NotNull(await db.MediaFiles.FindAsync(mediaId));
            Assert.Single(db.Replacements);
        }
    }

    [Fact]
    public async Task Scan_clears_stale_track_languages_when_a_file_changes()
    {
        WriteMediaFile("Movie.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        await using (var db = new OptimisarrDbContext(_options))
        {
            var media = await db.MediaFiles.SingleAsync();
            media.AudioLanguages = "eng, fra";
            media.SubtitleLanguages = "eng, spa";
            await db.SaveChangesAsync();
        }

        // The file changed on disk, so every probe result — including the track
        // languages the removal rules rely on — is stale and must be re-read.
        var fullPath = Path.Combine(_root, "Movie.mkv");
        File.WriteAllText(fullPath, "different content");
        File.SetLastWriteTimeUtc(fullPath, DateTime.UtcNow.AddMinutes(-30));

        await ScanAsync(library);

        await using (var db = new OptimisarrDbContext(_options))
        {
            var media = await db.MediaFiles.SingleAsync();
            Assert.Null(media.AudioLanguages);
            Assert.Null(media.SubtitleLanguages);
        }
    }

    [PosixFact]
    public async Task A_scan_records_how_many_names_point_at_each_discovered_file()
    {
        WriteMediaFile("Show/S01E01.mkv");
        var library = await CreateLibraryAsync();

        await ScanAsync(library);

        await using var db = new OptimisarrDbContext(_options);
        var file = await db.MediaFiles.SingleAsync();
        Assert.Equal(1, file.HardLinkCount);
    }

    [PosixFact]
    public async Task A_link_added_after_the_first_scan_is_picked_up_by_the_next_one()
    {
        // The case this whole feature exists for: a download client hardlinks a file that has
        // already been discovered. Nothing about the content changes, so the usual size/mtime
        // comparison sees nothing, and the count has to be refreshed on its own account.
        var path = WriteMediaFile("Show/S01E01.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);

        HardLink(path, Path.Combine(_root, "seeding.mkv"));

        var rescan = await ScanAsync(library);

        Assert.Equal(1, rescan.Updated);
        await using var db = new OptimisarrDbContext(_options);
        var file = await db.MediaFiles.SingleAsync(f => f.Path == path);
        Assert.Equal(2, file.HardLinkCount);
    }

    [PosixFact]
    public async Task Rescanning_an_unchanged_link_count_still_updates_nothing()
    {
        // Refreshing the count on every scan must not cost the library its idempotency.
        var path = WriteMediaFile("Show/S01E01.mkv");
        HardLink(path, Path.Combine(_root, "seeding.mkv"));
        var library = await CreateLibraryAsync();

        await ScanAsync(library);
        var second = await ScanAsync(library);

        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Updated);
    }

    private sealed class FilmProbe : IMediaProbeService
    {
        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(MediaProbeService.Parse("""
                {"streams":[
                  {"codec_type":"video","codec_name":"hevc","width":3840,"height":2160},
                  {"codec_type":"audio","codec_name":"truehd","tags":{"language":"eng","NUMBER_OF_BYTES":"4500000000"}},
                  {"codec_type":"audio","codec_name":"ac3","tags":{"language":"fra"}},
                  {"codec_type":"subtitle","codec_name":"subrip","tags":{"language":"deu","NUMBER_OF_BYTES-deu":"52000"}}
                ],"format":{"duration":"7200","format_name":"matroska,webm"}}
                """, ".mkv"));
    }

    [Fact]
    public async Task Probing_records_each_tracks_size_and_a_change_clears_them()
    {
        WriteMediaFile("Film.mkv");
        var library = await CreateLibraryAsync();
        await ScanAsync(library);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var service = new LibraryInventoryService(db, new LibraryScanner(), new FilmProbe(), new ImageMarkerService());
            var probed = await service.ProbeAsync((await db.MediaFiles.SingleAsync()).Id, CancellationToken.None);

            Assert.Equal("4500000000, ?", probed!.AudioTrackBytes);
            Assert.Equal("52000", probed.SubtitleTrackBytes);
        }

        var fullPath = Path.Combine(_root, "Film.mkv");
        File.WriteAllText(fullPath, "different content");
        File.SetLastWriteTimeUtc(fullPath, DateTime.UtcNow.AddMinutes(-30));
        await ScanAsync(library);

        await using (var db = new OptimisarrDbContext(_options))
        {
            var media = await db.MediaFiles.SingleAsync();
            Assert.Null(media.AudioTrackBytes);
            Assert.Null(media.SubtitleTrackBytes);
        }
    }

    private sealed class AudioProbe(string codec) : IMediaProbeService
    {
        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(MediaProbeService.Parse(
                "{\"streams\":[{\"codec_type\":\"audio\",\"codec_name\":\"" + codec + "\",\"channels\":2,\"sample_rate\":\"44100\",\"duration\":\"16\"}],\"format\":{\"duration\":\"16\",\"format_name\":\"" + codec + "\"}}"));
    }

    [Fact]
    public async Task Probing_a_music_file_records_the_tags_a_trim_would_lose_and_a_change_clears_them()
    {
        var path = WriteMediaFile("Album/Timed.mp3");
        await File.WriteAllBytesAsync(path, [.. MusicTagFixtures.Id3v2(4, MusicTagFixtures.Frame("SYLT", [0, .. "eng"u8.ToArray(), 2, 1, 0])),
            .. MusicTagFixtures.AudioFrames]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
        var library = await CreateLibraryAsync(MediaType.Music);
        await ScanAsync(library);
        int id;
        await using (var db = new OptimisarrDbContext(_options))
        {
            id = (await db.MediaFiles.SingleAsync()).Id;
            var service = new LibraryInventoryService(db, new LibraryScanner(), new AudioProbe("mp3"), new ImageMarkerService(), new MusicTagService());
            var probed = await service.ProbeAsync(id, CancellationToken.None);

            Assert.Equal("Some of its tags point at moments or places in the audio (SYLT), which a trim would move, so it is left alone.", probed!.TrimOnlyTagRefusal);
        }

        // The tags are edited: the old reason says nothing about the new file.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        await ScanAsync(library);
        await using var read = new OptimisarrDbContext(_options);
        Assert.Null((await read.MediaFiles.SingleAsync(file => file.Id == id)).TrimOnlyTagRefusal);
    }

    [Fact]
    public async Task A_music_file_with_tags_a_trim_keeps_has_no_refusal()
    {
        var path = WriteMediaFile("Album/Plain.flac");
        await File.WriteAllBytesAsync(path, MusicTagFixtures.Flac(MusicTagFixtures.FlacBlock(0, new byte[34]),
            MusicTagFixtures.FlacBlock(4, MusicTagFixtures.VorbisComment("x", ("TITLE", "T")), last: true)));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        var library = await CreateLibraryAsync(MediaType.Music);
        await ScanAsync(library);
        await using var db = new OptimisarrDbContext(_options);
        var service = new LibraryInventoryService(db, new LibraryScanner(), new AudioProbe("flac"), new ImageMarkerService(), new MusicTagService());

        var probed = await service.ProbeAsync((await db.MediaFiles.SingleAsync()).Id, CancellationToken.None);

        Assert.Null(probed!.TrimOnlyTagRefusal);
    }

    private sealed class BrokenTagReader : MusicTagService
    {
        public override Task<MusicTagRead> ReadAsync(string path, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the tag reader failed");
    }

    [Fact]
    public async Task A_tag_reader_failure_refuses_the_trim_but_still_probes_the_file()
    {
        // A file stuck at Discovered would be retried by every probe sweep ahead of the rest of the library.
        WriteMediaFile("Album/Broken.mp3");
        var library = await CreateLibraryAsync(MediaType.Music);
        await ScanAsync(library);
        await using var db = new OptimisarrDbContext(_options);
        var service = new LibraryInventoryService(db, new LibraryScanner(), new AudioProbe("mp3"), new ImageMarkerService(), new BrokenTagReader());

        var probed = await service.ProbeAsync((await db.MediaFiles.SingleAsync()).Id, CancellationToken.None);

        Assert.Equal(MediaFileStatus.Probed, probed!.Status);
        Assert.Equal("Its tags could not be read in full (reading them failed: the tag reader failed), so it is not trimmed without converting it.", probed.TrimOnlyTagRefusal);
    }

    private sealed class CoverArtVideoProbe(int pictures) : IMediaProbeService
    {
        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(MediaProbeService.Parse(
                "{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"h264\",\"width\":64,\"height\":64}"
                + string.Concat(Enumerable.Repeat(",{\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"disposition\":{\"attached_pic\":1}}", pictures))
                + "],\"format\":{\"duration\":\"16\",\"format_name\":\"mov,mp4,m4a,3gp,3g2,mj2\"}}"));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, "it has 2 pictures marked as cover art but only 1 in its tags, such as chapter pictures, and only those can be kept")]
    public async Task Probing_an_mp4_video_records_whether_its_tags_and_cover_art_can_be_copied(int probedPictures, string? refusal)
    {
        var path = WriteMediaFile("Films/Film.mp4");
        await File.WriteAllBytesAsync(path, Mp4TagFixtures.Video(Mp4TagFixtures.Box("udta",
            Mp4TagFixtures.ItunesMeta(Mp4TagFixtures.Box("covr", Mp4TagFixtures.DataBox(13, Mp4TagFixtures.Jpeg))))));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        var library = await CreateLibraryAsync(MediaType.Film);
        await ScanAsync(library);
        await using var db = new OptimisarrDbContext(_options);
        var service = new LibraryInventoryService(db, new LibraryScanner(), new CoverArtVideoProbe(probedPictures), new ImageMarkerService(), new MusicTagService());

        var probed = await service.ProbeAsync((await db.MediaFiles.SingleAsync()).Id, CancellationToken.None);

        Assert.Equal(MediaKind.Video, probed!.MediaKind);
        Assert.Equal(refusal, probed.Mp4TagRefusal);
    }

    private async Task<Library> CreateLibraryAsync(MediaType mediaType = MediaType.Tv)
    {
        await using var db = new OptimisarrDbContext(_options);
        var library = new Library { Name = "Test", Path = _root, MediaType = mediaType };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        return library;
    }

    private async Task<ScanSummary> ScanAsync(Library library)
    {
        await using var db = new OptimisarrDbContext(_options);
        var service = new LibraryInventoryService(db, new LibraryScanner(), new MediaProbeService(), new ImageMarkerService());
        return await service.ScanAsync(library, CancellationToken.None);
    }

    private string WriteMediaFile(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "content");
        // Make it settled (older than the default settling period).
        File.SetLastWriteTimeUtc(fullPath, DateTime.UtcNow.AddHours(-1));
        return fullPath;
    }

    private static void HardLink(string existing, string created)
    {
        Assert.True(Link(existing, created) == 0,
            $"link() failed with errno {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        // A new link changes the directory entry, not the file, so the linked file stays settled.
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string existing, string created);

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
