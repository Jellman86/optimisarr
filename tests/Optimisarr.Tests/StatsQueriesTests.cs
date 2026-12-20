using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class StatsQueriesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;

    public StatsQueriesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(_connection).Options;
        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();
    }

    [Fact]
    public void Saving_percent_is_size_weighted_and_safe_at_zero()
    {
        Assert.Equal(0.0, StatsQueries.SavingPercent(0, 0));
        Assert.Equal(50.0, StatsQueries.SavingPercent(1000, 500));
    }

    [Fact]
    public async Task Headline_savings_come_from_the_lifetime_tally_quarantine_from_rows()
    {
        await using (var db = CreateDb())
        {
            var library = new Library { Name = "Films", Path = "/data/film", MediaType = MediaType.Film };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            var fileId = await AddFileAsync(db, library.Id);

            // Only still-reversible (Replaced) rows feed the "awaiting review / reclaimable" figures;
            // the headline savings are independent of which rows currently exist.
            db.Replacements.AddRange(
                await ReplacementAsync(db, fileId, 1000, 400, ReplacementStatus.Replaced),
                await ReplacementAsync(db, fileId, 2000, 600, ReplacementStatus.Purged));
            await db.SaveChangesAsync();
        }

        await using var readDb = CreateDb();
        var lifetime = new LifetimeStats(FilesOptimised: 2, OriginalBytes: 3000, OptimisedBytes: 1000);
        var stats = await StatsQueries.GetAsync(readDb, lifetime, CancellationToken.None);

        // Headline reflects the durable tally, not a sum over current rows.
        Assert.Equal(2000, stats.BytesSaved);
        Assert.Equal(2, stats.FilesOptimised);
        Assert.Equal(3000, stats.OriginalBytes);
        // One Replaced entry is still in quarantine; its 1000 bytes are reclaimable on approve.
        Assert.Equal(1, stats.InQuarantine);
        Assert.Equal(1000, stats.QuarantineReclaimableBytes);
    }

    [Fact]
    public async Task Counts_jobs_by_lifecycle_state_and_libraries()
    {
        await using (var db = CreateDb())
        {
            var on = new Library { Name = "On", Path = "/a", MediaType = MediaType.Film, Enabled = true };
            var off = new Library { Name = "Off", Path = "/b", MediaType = MediaType.Tv, Enabled = false };
            db.Libraries.AddRange(on, off);
            await db.SaveChangesAsync();
            var fileId = await AddFileAsync(db, on.Id);

            foreach (var status in new[]
                     {
                         JobStatus.Queued, JobStatus.Queued, JobStatus.Transcoding,
                         JobStatus.ReadyToReplace, JobStatus.Failed,
                     })
            {
                db.Jobs.Add(new Job { MediaFileId = fileId, Status = status });
            }
            db.Jobs.Add(new Job { MediaFileId = fileId, Type = JobType.Preview, Status = JobStatus.Queued });
            db.Jobs.Add(new Job { MediaFileId = fileId, Type = JobType.Calibration, Status = JobStatus.Transcoding });
            db.Jobs.Add(new Job { MediaFileId = fileId, Type = JobType.Calibration, Status = JobStatus.Failed });
            await db.SaveChangesAsync();
        }

        await using var readDb = CreateDb();
        var stats = await StatsQueries.GetAsync(readDb, LifetimeStats.Empty, CancellationToken.None);

        Assert.Equal(2, stats.Queued);
        Assert.Equal(1, stats.Running);
        Assert.Equal(1, stats.ReadyToReplace);
        Assert.Equal(1, stats.Failed);
        Assert.Equal(2, stats.Libraries);
        Assert.Equal(1, stats.EnabledLibraries);
    }

    [Fact]
    public async Task Breaks_down_completed_savings_by_library_excluding_rollbacks_and_non_savings()
    {
        await using (var db = CreateDb())
        {
            var films = new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film };
            var tv = new Library { Name = "TV", Path = "/data/tv", MediaType = MediaType.Tv };
            var photos = new Library { Name = "Photos", Path = "/data/photos", MediaType = MediaType.Photo };
            db.Libraries.AddRange(films, tv, photos);
            await db.SaveChangesAsync();

            var filmFile = await AddFileAsync(db, films.Id);
            var tvFile = await AddFileAsync(db, tv.Id);
            var photoFile = await AddFileAsync(db, photos.Id);

            // TV saves 3000 bytes across 2 completed jobs (should sort first).
            db.Jobs.AddRange(
                new Job { MediaFileId = tvFile, LibraryId = tv.Id, Status = JobStatus.Completed, SourceSizeBytes = 2500, OutputSizeBytes = 500 },
                new Job { MediaFileId = tvFile, LibraryId = tv.Id, Status = JobStatus.Completed, SourceSizeBytes = 1500, OutputSizeBytes = 500 });

            // Films has one kept job (saves 800) and one rolled-back job (must be excluded), plus a Preview job (excluded).
            db.Jobs.Add(new Job { MediaFileId = filmFile, LibraryId = films.Id, Status = JobStatus.Completed, SourceSizeBytes = 1200, OutputSizeBytes = 400 });
            db.Jobs.Add(new Job { MediaFileId = filmFile, LibraryId = films.Id, Type = JobType.Preview, Status = JobStatus.Completed, SourceSizeBytes = 5000, OutputSizeBytes = 100 });
            var rolledBackJob = new Job { MediaFileId = filmFile, LibraryId = films.Id, Status = JobStatus.Completed, SourceSizeBytes = 9000, OutputSizeBytes = 1000 };
            db.Jobs.Add(rolledBackJob);
            await db.SaveChangesAsync();
            db.Replacements.Add(new Replacement
            {
                JobId = rolledBackJob.Id,
                MediaFileId = filmFile,
                OriginalPath = "/data/films/rb.mkv",
                QuarantinePath = "/trash/rb.mkv",
                FinalPath = "/data/films/rb.mkv",
                OriginalSizeBytes = 9000,
                NewSizeBytes = 1000,
                Status = ReplacementStatus.RolledBack,
            });

            // Photos grew (negative net savings) -> omitted.
            db.Jobs.Add(new Job { MediaFileId = photoFile, LibraryId = photos.Id, Status = JobStatus.Completed, SourceSizeBytes = 500, OutputSizeBytes = 600 });
            await db.SaveChangesAsync();
        }

        await using var readDb = CreateDb();
        var stats = await StatsQueries.GetAsync(readDb, LifetimeStats.Empty, CancellationToken.None);

        Assert.NotNull(stats.ByLibrary);
        Assert.Equal(2, stats.ByLibrary!.Count);

        Assert.Equal("TV", stats.ByLibrary[0].LibraryName);
        Assert.Equal("Tv", stats.ByLibrary[0].MediaType);
        Assert.Equal(3000, stats.ByLibrary[0].BytesSaved);
        Assert.Equal(4000, stats.ByLibrary[0].OriginalBytes);
        Assert.Equal(1000, stats.ByLibrary[0].OptimisedBytes);
        Assert.Equal(2, stats.ByLibrary[0].FilesOptimised);

        Assert.Equal("Films", stats.ByLibrary[1].LibraryName);
        Assert.Equal("Film", stats.ByLibrary[1].MediaType);
        Assert.Equal(800, stats.ByLibrary[1].BytesSaved);
        Assert.Equal(1, stats.ByLibrary[1].FilesOptimised);
    }

    private static async Task<int> AddFileAsync(OptimisarrDbContext db, int libraryId, string? path = null)
    {
        var file = new MediaFile
        {
            LibraryId = libraryId,
            Path = path ?? $"/data/lib-{libraryId}/x.mkv",
            RelativePath = "x.mkv",
            SizeBytes = 1000,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();
        return file.Id;
    }

    private static async Task<Replacement> ReplacementAsync(
        OptimisarrDbContext db, int fileId, long originalBytes, long newBytes, ReplacementStatus status)
    {
        var job = new Job { MediaFileId = fileId, Status = JobStatus.Completed };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return new Replacement
        {
            JobId = job.Id,
            MediaFileId = fileId,
            OriginalPath = "/data/film/x.mkv",
            QuarantinePath = "/trash/x.mkv",
            FinalPath = "/data/film/x.mkv",
            OriginalSizeBytes = originalBytes,
            NewSizeBytes = newBytes,
            Status = status,
        };
    }

    private OptimisarrDbContext CreateDb() => new(_options);

    public void Dispose() => _connection.Dispose();
}
