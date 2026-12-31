using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class MigrationTests : IDisposable
{
    [Fact]
    public async Task Perceptual_worker_state_preserves_legacy_workers_and_leases_and_enforces_json_budgets()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261013201344_AddAdaptiveAudioImageQuality");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Workers (Id, Name, OperatingSystem, Architecture, ProtocolVersion, VideoEncoders,
                HardwareDecoders, Vmaf, FreeScratchBytes, MaxConcurrency, PairedAt)
            VALUES (1, 'Legacy worker', 'linux', 'x64', 10, 'libx265', '', 'Cpu', 1024, 1, '2026-10-14T00:00:00+00:00');
            """);
        // Write the historical schema directly: current entities include columns
        // introduced after this migration boundary.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Id, Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES (1, 'Music', 'fixtures', 'Other', 'ConservativeHevc', 1,
                '2026-10-14T00:00:00+00:00', '2026-10-14T00:00:00+00:00');
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO MediaFiles (Id, LibraryId, Path, RelativePath, SizeBytes, ModifiedAt, DiscoveredAt, UpdatedAt, Status, MediaKind)
            VALUES (1, 1, 'fixtures/source.flac', 'source.flac', 0, '2026-10-12T00:00:00+00:00',
                '2026-10-12T00:00:00+00:00', '2026-10-12T00:00:00+00:00', 'Discovered', 'Unknown');
            """);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Jobs (Id, MediaFileId, LibraryId, Status, Type, Priority, Progress, Attempt,
                ExecutionAttempt, QualityRetryCount, BypassSizePreflight, IgnoreMediaActivity,
                PreferSoftwareDecode, EnqueuedAt, UpdatedAt)
            VALUES (1, 1, 1, 'Leased', 'Normal', 0, 0, 0, 0, 0, 0, 0, 0,
                '2026-10-14T00:00:00+00:00', '2026-10-14T00:00:00+00:00');
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO JobLeases (Id, JobId, WorkerId, ExecutionAttempt, AcquiredAt, ExpiresAt, State)
            VALUES ('11111111-1111-1111-1111-111111111111', 1, 1, 0,
                '2026-10-14T00:00:00+00:00', '2026-10-15T00:00:00+00:00', 'Held');
            """);
        await migrator.MigrateAsync();
        var worker = await db.Workers.SingleAsync();
        var lease = await db.JobLeases.SingleAsync();
        Assert.Equal(10, worker.ProtocolVersion);
        Assert.Null(worker.PerceptualCapabilitiesJson);
        Assert.Null(lease.PerceptualSearchStateJson);
        worker.PerceptualCapabilitiesJson = "{\"imageEncoders\":[\"libwebp\"]}";
        lease.PerceptualSearchStateJson = "{\"sourceRejected\":true}";
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        worker = await db.Workers.SingleAsync();
        lease = await db.JobLeases.SingleAsync();
        Assert.Equal("{\"imageEncoders\":[\"libwebp\"]}", worker.PerceptualCapabilitiesJson);
        Assert.Equal("{\"sourceRejected\":true}", lease.PerceptualSearchStateJson);
        lease.PerceptualSearchStateJson = "{\"padding\":\"" + new string('x', 262144) + "\"}";
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        lease.PerceptualSearchStateJson = "{\"sourceRejected\":true}";
        worker.PerceptualCapabilitiesJson = "not-json";
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Worker_super_resolution_proof_is_added_without_losing_paired_workers_or_their_leases()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261229081704_DropDiagnosticCaptureTables");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Workers (Id, Name, OperatingSystem, Architecture, ProtocolVersion, VideoEncoders,
                AudioEncoders, HardwareDecoders, SidecarVersion, Vmaf, FreeScratchBytes, MaxConcurrency, PairedAt)
            VALUES (1, 'Protocol 17 worker', 'windows', 'x64', 17, 'hevc_nvenc', '', '', '', 'Cpu', 1024, 1, '2026-12-30T00:00:00+00:00');
            INSERT INTO Libraries (Id, Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES (1, 'Films', 'fixtures', 'Film', 'ConservativeHevc', 1, '2026-12-30T00:00:00+00:00', '2026-12-30T00:00:00+00:00');
            INSERT INTO MediaFiles (Id, LibraryId, Path, RelativePath, SizeBytes, ModifiedAt, DiscoveredAt, UpdatedAt, Status, MediaKind)
            VALUES (1, 1, 'fixtures/a.mkv', 'a.mkv', 0, '2026-12-30T00:00:00+00:00', '2026-12-30T00:00:00+00:00',
                '2026-12-30T00:00:00+00:00', 'Discovered', 'Video');
            INSERT INTO Jobs (Id, MediaFileId, LibraryId, Status, Type, Priority, Progress, Attempt,
                ExecutionAttempt, QualityRetryCount, BypassSizePreflight, IgnoreMediaActivity, PreferSoftwareDecode, EnqueuedAt, UpdatedAt)
            VALUES (1, 1, 1, 'Leased', 'Normal', 0, 0, 0, 0, 0, 0, 0, 0, '2026-12-30T00:00:00+00:00', '2026-12-30T00:00:00+00:00');
            INSERT INTO JobLeases (Id, JobId, WorkerId, ExecutionAttempt, AcquiredAt, ExpiresAt, State)
            VALUES ('11111111-1111-1111-1111-111111111111', 1, 1, 0, '2026-12-30T00:00:00+00:00', '2026-12-31T00:00:00+00:00', 'Held');
            """);

        // Rebuilding the table runs outside a transaction, so a server stopped halfway could not start again.
        Assert.DoesNotContain("ef_temp", migrator.GenerateScript("20261229081704_DropDiagnosticCaptureTables", "20261231085848_AddWorkerSuperResolutionCapabilities"));
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var worker = await db.Workers.SingleAsync();
        Assert.Equal((17, "hevc_nvenc"), (worker.ProtocolVersion, worker.VideoEncoders));
        Assert.Null(worker.SuperResolutionCapabilitiesJson);
        Assert.Equal(1, await db.JobLeases.CountAsync());
        worker.SuperResolutionCapabilitiesJson = "{\"engines\":[]}";
        await db.SaveChangesAsync();
        foreach (var refused in new[] { "not-json", "{\"padding\":\"" + new string('x', 16384) + "\"}" })
        {
            worker.SuperResolutionCapabilitiesJson = refused;
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Quality_first_migration_preserves_fixed_libraries_and_is_idempotent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261012122056_AddWorkerResultUploadSeal");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Music', '/data/music', 'Music', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var library = await db.Libraries.SingleAsync();
        Assert.False(library.AdaptiveAudioQuality);
        Assert.False(library.AdaptiveImageQuality);
        Assert.False(library.AdaptiveSoundtrackQuality);
        library.AdaptiveAudioQuality = true;
        library.AudioQualityGateEnabled = true;
        library.MaximumAudioQualityDistance = 0.02;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var restored = await db.Libraries.SingleAsync();
        Assert.True(restored.AdaptiveAudioQuality);
        Assert.True(restored.AudioQualityGateEnabled);
        Assert.Equal(0.02, restored.MaximumAudioQualityDistance);
    }

    [Fact]
    public async Task Silence_trim_migration_leaves_existing_libraries_off_with_usable_defaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261119201056_AcceptBelowTarget");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Music', '/data/music', 'Music', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var library = await db.Libraries.SingleAsync();
        Assert.False(library.TrimAudioSilence);
        Assert.Equal(-60, library.AudioSilenceThresholdDb);
        Assert.Equal(2, library.AudioSilenceMinimumSeconds);
    }

    [Fact]
    public async Task Trim_without_converting_migration_leaves_existing_libraries_off()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261119212019_TrimAudioSilence");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt, TrimAudioSilence)
            VALUES ('Music', '/data/music', 'Music', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00', 1);
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var library = await db.Libraries.SingleAsync();
        Assert.True(library.TrimAudioSilence);
        Assert.False(library.TrimSilenceWithoutConverting);
    }

    [Fact]
    public async Task Track_size_migration_leaves_existing_libraries_without_a_minimum()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261126211649_RecordTagsATrimCannotKeep");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt, KeepAudioLanguages)
            VALUES ('Films', '/data/films', 'Film', 'TrackCleanup', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00', 'eng');
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var library = await db.Libraries.SingleAsync();
        Assert.Equal("eng", library.KeepAudioLanguages);
        Assert.Null(library.MinimumTrackRemovalSavingPercent);
        Assert.Null(library.MinimumTrackRemovalSavingBytes);
    }

    [Fact]
    public async Task Keyframe_interval_migration_leaves_existing_libraries_on_the_encoder_default()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261126231643_RecordTrackSizesForTrackCleanupMinimum");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var library = await db.Libraries.SingleAsync();
        Assert.Equal("Films", library.Name);
        Assert.Null(library.KeyframeIntervalSeconds);
    }

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        "optimisarr-tests",
        $"{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Upload_seal_migration_preserves_existing_leases_and_is_idempotent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261011194526_AddDedupeActionJournal");
        // Write the historical schema directly: current entities include columns
        // introduced after this migration boundary.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Id, Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES (1, 'Legacy uploads', 'legacy', 'Film', 'ConservativeHevc', 1,
                '2026-10-12T00:00:00+00:00', '2026-10-12T00:00:00+00:00');
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO MediaFiles (Id, LibraryId, Path, RelativePath, SizeBytes, ModifiedAt, DiscoveredAt, UpdatedAt, Status, MediaKind)
            VALUES (1, 1, 'legacy/source.mkv', 'source.mkv', 0, '2026-10-12T00:00:00+00:00',
                '2026-10-12T00:00:00+00:00', '2026-10-12T00:00:00+00:00', 'Discovered', 'Unknown');
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Workers (Id, Name, OperatingSystem, Architecture, ProtocolVersion, VideoEncoders,
                HardwareDecoders, Vmaf, FreeScratchBytes, MaxConcurrency, PairedAt)
            VALUES (1, 'Legacy worker', 'linux', 'x64', 10, 'libx265', '', 'Cpu', 1024, 1, '2026-10-12T00:00:00+00:00');
            """);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Jobs (Id, MediaFileId, LibraryId, Status, Priority, Attempt, Progress, EnqueuedAt, UpdatedAt)
            VALUES (1, 1, 1, 'Leased', 0, 0, 0, '2026-10-12T00:00:00+00:00', '2026-10-12T00:00:00+00:00');
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO JobLeases (Id, JobId, WorkerId, ExecutionAttempt, AcquiredAt, ExpiresAt, State)
            VALUES ('11111111-1111-1111-1111-111111111111', 1, 1, 0,
                '2026-10-12T00:00:00+00:00', '2026-10-13T00:00:00+00:00', 'Held');
            """);
        await migrator.MigrateAsync();
        var lease = await db.JobLeases.SingleAsync();
        Assert.Equal(Optimisarr.Core.Workers.LeaseState.Held, lease.State);
        Assert.Null(lease.ResultUploadGeneration); Assert.Null(lease.ResultUploadBinding);
        Assert.Null(lease.ResultUploadPath); Assert.Null(lease.ResultUploadSealedBytes);
        lease.ResultUploadGeneration = Guid.NewGuid(); lease.ResultUploadBinding = new('a', 64);
        lease.ResultUploadPath = "staging.partial"; lease.ResultUploadSealedBytes = 7;
        await db.SaveChangesAsync(); await migrator.MigrateAsync(); db.ChangeTracker.Clear();
        var restored = await db.JobLeases.SingleAsync();
        Assert.Equal(lease.ResultUploadGeneration, restored.ResultUploadGeneration);
        Assert.Equal(7, restored.ResultUploadSealedBytes);
        restored.ResultUploadSealedBytes = -1;
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Image_perceptual_migration_defaults_off_preserves_ssim_and_remigrates_without_resetting_opt_in()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261002144723_AddSoundtrackQuality");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, MinimumImageSsim, CreatedAt, UpdatedAt)
            VALUES ('Photos', '/data/photos', 'Photo', 'ConservativeHevc', 1, 0.97,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var library = await db.Libraries.SingleAsync();
        Assert.False(library.ImagePerceptualReportingEnabled);
        Assert.False(library.ImagePerceptualGateEnabled);
        Assert.Null(library.MinimumImagePerceptualScore);
        Assert.Equal(0.97, library.MinimumImageSsim);
        library.ImagePerceptualReportingEnabled = true;
        library.ImagePerceptualGateEnabled = true;
        library.MinimumImagePerceptualScore = 80;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var restored = await db.Libraries.SingleAsync();
        Assert.True(restored.ImagePerceptualReportingEnabled);
        Assert.True(restored.ImagePerceptualGateEnabled);
        Assert.Equal(80, restored.MinimumImagePerceptualScore);
        Assert.Equal(0.97, restored.MinimumImageSsim);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }


    [Fact]
    public async Task Existing_watchers_keep_showing_who_is_watching_and_a_hidden_choice_survives_remigration()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261002144723_AddSoundtrackQuality");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO ActivityWatchers (Name, Type, BaseUrl, Enabled, RefreshOnReplace, CreatedAt, UpdatedAt)
            VALUES ('Plex', 'Plex', 'http://plex:32400', 1, 1, '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var watcher = await db.ActivityWatchers.SingleAsync();
        Assert.True(watcher.ShowViewerNames);
        watcher.ShowViewerNames = false;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.False((await db.ActivityWatchers.SingleAsync()).ShowViewerNames);
    }

    [Fact]
    public async Task Existing_video_library_soundtrack_checks_default_off_and_repeated_migration_preserves_opt_in()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261002114547_AddAudioQualityGate");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var library = await db.Libraries.SingleAsync();
        Assert.False(library.SoundtrackQualityReportingEnabled);
        Assert.False(library.SoundtrackQualityGateEnabled);
        Assert.Null(library.MaximumSoundtrackQualityDistance);
        library.SoundtrackQualityReportingEnabled = true;
        library.SoundtrackQualityGateEnabled = true;
        library.MaximumSoundtrackQualityDistance = 0;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var restored = await db.Libraries.SingleAsync();
        Assert.True(restored.SoundtrackQualityReportingEnabled);
        Assert.True(restored.SoundtrackQualityGateEnabled);
        Assert.Equal(0, restored.MaximumSoundtrackQualityDistance);
    }

    [Fact]
    public async Task Review_migrations_preserve_populated_history_and_exact_offset_times()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260925080923_AddJobSourceSize");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO MediaFiles (Path,RelativePath,SizeBytes,ModifiedAt,DiscoveredAt,UpdatedAt,Status,MediaKind)
            VALUES ('/synthetic/old.mkv','old.mkv',100,'2026-01-01T00:00:00+00:00',
                '2026-01-01T00:00:00+00:00','2026-01-01T00:00:00+00:00','Probed','Video');
            INSERT INTO Jobs (Attempt,BypassSizePreflight,ExecutionAttempt,IgnoreMediaActivity,
                PreferSoftwareDecode,Progress,QualityRetryCount,MediaFileId,Type,Status,Priority,EnqueuedAt,UpdatedAt)
            VALUES (0,0,1,0,0,0,0,1,'Normal','Failed',0,'2026-01-01 12:00:00.0000001+05:00','2026-01-01T00:00:00+00:00');
            INSERT INTO Replacements (JobId,MediaFileId,OriginalPath,QuarantinePath,FinalPath,
                OriginalSizeBytes,NewSizeBytes,CrossFilesystem,Status,ReplacedAt)
            VALUES (1,1,'/synthetic/old.mkv','/synthetic/quarantine.mkv','/synthetic/new.mkv',100,50,0,
                'Pending','2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.VmafModel);
        job.VmafModel = "vmaf_v0.6.1";
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        Assert.Equal("vmaf_v0.6.1", (await db.Jobs.AsNoTracking().SingleAsync()).VmafModel);
        Assert.Null(job.VerifiedSourceSha256);
        Assert.Null(job.VerifiedOutputSha256);
        var expected = new DateTimeOffset(2026, 1, 1, 7, 0, 0, TimeSpan.Zero).AddTicks(1).UtcTicks;
        Assert.Equal(expected, await db.Jobs.Select(j => EF.Property<long>(j, "QueueEnqueuedUtcTicks")).SingleAsync());
        Assert.Equal(expected, await db.Jobs.Select(j => EF.Property<long>(j, "QueueEffectiveUtcTicks")).SingleAsync());
        Assert.Equal(ReplacementStatus.Pending, (await db.Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Opus_channel_layout_migration_defaults_on_and_remigrating_preserves_the_opt_out()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261012122056_AddWorkerResultUploadSeal");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Films', '/data/films', 'Tv', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var library = await db.Libraries.SingleAsync();
        Assert.True(library.NormalizeOpusChannelLayout);
        library.NormalizeOpusChannelLayout = false;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.False((await db.Libraries.SingleAsync()).NormalizeOpusChannelLayout);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Migrations_apply_to_an_empty_sqlite_database()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        db.AppSettings.Add(new AppSetting { Key = "migration.smoke", Value = "ok" });
        await db.SaveChangesAsync();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        await db.Database.MigrateAsync();
        Assert.Equal(applied, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.Equal("ok", (await db.AppSettings.SingleAsync()).Value);
    }

    [Fact]
    public async Task Existing_music_libraries_keep_reporting_off_and_repeated_migration_preserves_opt_in()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261001112013_FreezeJobVmafModel");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Libraries (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES ('Music', '/data/music', 'Music', 'ConservativeHevc', 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        var library = await db.Libraries.SingleAsync();
        Assert.False(library.AudioQualityReportingEnabled);
        Assert.False(library.AudioQualityGateEnabled);
        Assert.Null(library.MaximumAudioQualityDistance);
        library.AudioQualityReportingEnabled = true;
        library.AudioQualityGateEnabled = true;
        library.MaximumAudioQualityDistance = 0.005;
        await db.SaveChangesAsync();
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        Assert.True((await db.Libraries.SingleAsync()).AudioQualityReportingEnabled);
        Assert.True((await db.Libraries.SingleAsync()).AudioQualityGateEnabled);
        Assert.Equal(0.005, (await db.Libraries.SingleAsync()).MaximumAudioQualityDistance);
    }

    [Fact]
    public async Task Existing_libraries_migrate_to_the_fixed_quality_path()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260717193930_AddCalibrationActivityBypass");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        Assert.Equal(
            Optimisarr.Core.Queue.VideoQualityStrategy.Fixed,
            (await db.Libraries.SingleAsync()).VideoQualityStrategy);
    }

    [Fact]
    public async Task Avif_library_overrides_migrate_to_the_proven_webp_target()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260713212602_AddKeepAudioLanguages");
        // Seed at the historical schema boundary without asking the current EF model to insert
        // columns that did not exist in that build.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt, TargetImageFormat)
            VALUES
                ('Photos', '/data/photos', 'Photo', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00', 'AVIF');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        Assert.Equal("webp", (await db.Libraries.SingleAsync()).TargetImageFormat);
    }

    [Fact]
    public async Task Existing_probed_videos_with_audio_are_queued_for_language_reprobe()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260713210047_TrackVideoProfile");
        // Recreate the real upgrade boundary: these rows were probed by a build whose schema had
        // no AudioLanguages column. Raw SQL keeps this test independent of later model additions.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Mixed', '/data/mixed', 'Other', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');

            INSERT INTO MediaFiles
                (LibraryId, Path, RelativePath, SizeBytes, ModifiedAt, DiscoveredAt, UpdatedAt,
                 Status, MediaKind, AudioTrackCount)
            VALUES
                ((SELECT Id FROM Libraries WHERE Path = '/data/mixed'),
                 '/data/mixed/movie.mkv', 'movie.mkv', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 '2026-01-01T00:00:00+00:00', 'Probed', 'Video', 2),
                ((SELECT Id FROM Libraries WHERE Path = '/data/mixed'),
                 '/data/mixed/song.flac', 'song.flac', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 '2026-01-01T00:00:00+00:00', 'Probed', 'Audio', 1);
            """);

        // Migrate to the latest schema (not just the reprobe boundary) so the read below can use
        // the current EF model — reading at a historical checkpoint breaks whenever a later
        // migration adds a column. The rows this test asserts on are untouched past the boundary.
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var files = await db.MediaFiles.OrderBy(file => file.RelativePath).ToListAsync();
        Assert.Equal(MediaFileStatus.Discovered, files.Single(file => file.MediaKind == Optimisarr.Core.Domain.MediaKind.Video).Status);
        Assert.Equal(MediaFileStatus.Probed, files.Single(file => file.MediaKind == Optimisarr.Core.Domain.MediaKind.Audio).Status);
        Assert.All(files, file => Assert.Null(file.AudioLanguages));
    }

    [Fact]
    public async Task Existing_probed_videos_with_subtitles_are_queued_for_language_reprobe()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260716124510_TrackCalibrationReferenceOffset");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Mixed', '/data/mixed', 'Other', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');

            INSERT INTO MediaFiles
                (LibraryId, Path, RelativePath, SizeBytes, ModifiedAt, DiscoveredAt, UpdatedAt,
                 Status, MediaKind, SubtitleTrackCount)
            VALUES
                ((SELECT Id FROM Libraries WHERE Path = '/data/mixed'),
                 '/data/mixed/with-subs.mkv', 'with-subs.mkv', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 '2026-01-01T00:00:00+00:00', 'Probed', 'Video', 2),
                ((SELECT Id FROM Libraries WHERE Path = '/data/mixed'),
                 '/data/mixed/no-subs.mkv', 'no-subs.mkv', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 '2026-01-01T00:00:00+00:00', 'Probed', 'Video', 0),
                ((SELECT Id FROM Libraries WHERE Path = '/data/mixed'),
                 '/data/mixed/lyrics.flac', 'lyrics.flac', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 '2026-01-01T00:00:00+00:00', 'Probed', 'Audio', 1);
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var files = await db.MediaFiles.OrderBy(file => file.RelativePath).ToListAsync();
        Assert.Equal(
            MediaFileStatus.Discovered,
            files.Single(file => file.RelativePath == "with-subs.mkv").Status);
        Assert.Equal(
            MediaFileStatus.Probed,
            files.Single(file => file.RelativePath == "no-subs.mkv").Status);
        Assert.Equal(
            MediaFileStatus.Probed,
            files.Single(file => file.RelativePath == "lyrics.flac").Status);
        Assert.All(files, file => Assert.Null(file.SubtitleLanguages));
    }

    [Fact]
    public async Task Legacy_global_vmaf_policy_is_materialised_per_library_and_removed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260715174521_AddLibraryVmafPolicy");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');

            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt,
                 VmafQualityGateEnabled, MinVmafHarmonicMean, MinVmafMin,
                 MinVmafCatastrophicMin, ClipVmafEnabled, VmafFrameSubsample)
            VALUES
                ('Archive', '/data/archive', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00',
                 0, 96, 90, 70, 0, 1);

            INSERT INTO AppSettings ("Key", "Value", UpdatedAt) VALUES
                ('verification.qualityGateEnabled', 'True', '2026-01-01T00:00:00+00:00'),
                ('verification.minimumVmafHarmonicMean', '88', '2026-01-01T00:00:00+00:00'),
                ('verification.minimumVmafMin', '72', '2026-01-01T00:00:00+00:00'),
                ('verification.minimumVmafCatastrophicMin', '42', '2026-01-01T00:00:00+00:00'),
                ('verification.clipVmafEnabled', 'True', '2026-01-01T00:00:00+00:00'),
                ('verification.vmafFrameSubsample', '3', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var films = await db.Libraries.SingleAsync(library => library.Path == "/data/films");
        Assert.True(films.VmafQualityGateEnabled);
        Assert.Equal(88, films.MinVmafHarmonicMean);
        Assert.Equal(72, films.MinVmafMin);
        Assert.Equal(42, films.MinVmafCatastrophicMin);
        Assert.True(films.ClipVmafEnabled);
        Assert.Equal(3, films.VmafFrameSubsample);

        var archive = await db.Libraries.SingleAsync(library => library.Path == "/data/archive");
        Assert.False(archive.VmafQualityGateEnabled);
        Assert.Equal(96, archive.MinVmafHarmonicMean);
        Assert.Equal(90, archive.MinVmafMin);
        Assert.Equal(70, archive.MinVmafCatastrophicMin);
        Assert.False(archive.ClipVmafEnabled);
        Assert.Equal(1, archive.VmafFrameSubsample);
        Assert.DoesNotContain(
            await db.AppSettings.Select(setting => setting.Key).ToListAsync(),
            key => key.StartsWith("verification.minimumVmaf", StringComparison.Ordinal)
                || key is "verification.qualityGateEnabled"
                    or "verification.clipVmafEnabled"
                    or "verification.vmafFrameSubsample");
    }

    [Fact]
    public async Task Legacy_global_verification_gates_are_materialised_per_library_and_removed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260727065739_AddAdaptiveVideoQuality");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');

            INSERT INTO AppSettings ("Key", "Value", UpdatedAt) VALUES
                ('verification.durationTolerancePercent', '2.5', '2026-01-01T00:00:00+00:00'),
                ('verification.requireAudioRetained', 'False', '2026-01-01T00:00:00+00:00'),
                ('verification.requireSubtitlesRetained', 'True', '2026-01-01T00:00:00+00:00'),
                ('verification.requireSizeReduction', 'False', '2026-01-01T00:00:00+00:00'),
                ('verification.audioLoudnessGateEnabled', 'True', '2026-01-01T00:00:00+00:00'),
                ('verification.maxLoudnessDriftLufs', '1.5', '2026-01-01T00:00:00+00:00'),
                ('verification.audioClippingGateEnabled', 'True', '2026-01-01T00:00:00+00:00'),
                ('verification.maxTruePeakDbtp', '-1', '2026-01-01T00:00:00+00:00'),
                ('verification.imageQualityGateEnabled', 'False', '2026-01-01T00:00:00+00:00'),
                ('verification.minimumImageSsim', '0.98', '2026-01-01T00:00:00+00:00'),
                ('verification.imageMetadataGateEnabled', 'False', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var films = await db.Libraries.SingleAsync();
        Assert.Equal(2.5, films.DurationTolerancePercent);
        Assert.False(films.RequireAudioRetained);
        Assert.True(films.RequireSubtitlesRetained);
        Assert.False(films.RequireSizeReduction);
        Assert.True(films.AudioLoudnessGateEnabled);
        Assert.Equal(1.5, films.MaxLoudnessDriftLufs);
        Assert.True(films.AudioClippingGateEnabled);
        Assert.Equal(-1, films.MaxTruePeakDbtp);
        Assert.False(films.ImageQualityGateEnabled);
        Assert.Equal(0.98, films.MinimumImageSsim);
        Assert.False(films.ImageMetadataGateEnabled);
        Assert.DoesNotContain(
            await db.AppSettings.Select(setting => setting.Key).ToListAsync(),
            key => key.StartsWith("verification.", StringComparison.Ordinal)
                && key is not "verification.qualityGateEnabled"
                    and not "verification.minimumVmafHarmonicMean"
                    and not "verification.minimumVmafMin"
                    and not "verification.minimumVmafCatastrophicMin"
                    and not "verification.clipVmafEnabled"
                    and not "verification.vmafFrameSubsample");
    }

    [Fact]
    public async Task Missing_legacy_verification_settings_materialise_conservative_defaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260727065739_AddAdaptiveVideoQuality");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var films = await db.Libraries.SingleAsync();
        Assert.Equal(1, films.DurationTolerancePercent);
        Assert.True(films.RequireAudioRetained);
        Assert.False(films.RequireSubtitlesRetained);
        Assert.True(films.RequireSizeReduction);
        Assert.False(films.AudioLoudnessGateEnabled);
        Assert.Equal(1, films.MaxLoudnessDriftLufs);
        Assert.False(films.AudioClippingGateEnabled);
        Assert.Equal(0, films.MaxTruePeakDbtp);
        Assert.True(films.ImageQualityGateEnabled);
        Assert.Equal(0.95, films.MinimumImageSsim);
        Assert.True(films.ImageMetadataGateEnabled);
    }

    [Fact]
    public async Task An_upgraded_library_materialises_a_readable_content_tune()
    {
        // The generated migration defaulted the new enum column to "", which is not a member and
        // throws on materialisation — every existing library would fail to load. This proves the
        // corrected "None" default actually reads back through the string converter.
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260824191153_AddJobSourceHash");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Films', '/data/films', 'Film', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var films = await db.Libraries.SingleAsync();
        Assert.Equal(Optimisarr.Core.Queue.ContentTune.None, films.ContentTune);
        Assert.Null(films.MaxBitrateKbps);
        Assert.False(films.StrongerAdaptiveQuantisation);
        // And the exclusions from the same release upgrade to their off state.
        Assert.False(films.ExcludeHardLinkedFiles);
        Assert.Null(films.SkipSourceCodecs);
        // The later slices — bitrate floor, downscale, black-bar crop — likewise arrive off. A
        // library that never asked for any of this must encode exactly as it did before upgrading.
        Assert.Null(films.MinBitrateKbps);
        Assert.Null(films.VideoDownscaleHeight);
        Assert.False(films.CropBlackBars);
        Assert.Null(films.MaxFrameRate);
        // And placement arrives as "anywhere": exactly how jobs were placed before the choice.
        Assert.Equal(Optimisarr.Core.Queue.WorkPlacement.Anywhere, films.WorkPlacement);
    }

    [Fact]
    public async Task An_upgraded_library_reads_back_super_resolution_off_with_the_recommended_check()
    {
        // EF generated "" for the new enum column, which is not a member and would fail every
        // existing library on load; the corrected default must read back.
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;

        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261030132014_AddAdaptiveSoundtrackQuality");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Libraries
                (Name, Path, MediaType, RuleProfile, Enabled, CreatedAt, UpdatedAt)
            VALUES
                ('Anime', '/data/anime', 'Tv', 'ConservativeHevc', 1,
                 '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);

        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();

        var anime = await db.Libraries.SingleAsync();
        Assert.False(anime.SuperResolutionEnabled);
        Assert.Equal(Optimisarr.Core.SuperResolution.SuperResolutionQualityCheck.BrokenFramesOnly, anime.SuperResolutionQualityCheck);
    }

    public void Dispose()
    {
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task Import_webhook_migration_leaves_existing_connections_working_with_the_webhook_off()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261126231643_RecordTrackSizesForTrackCleanupMinimum");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO ArrConnections (Name, Type, BaseUrl, ApiKey, Enabled, RescanAfterChanges, CreatedAt, UpdatedAt)
            VALUES ('Sonarr', 'Sonarr', 'http://sonarr:8989', 'key', 1, 1,
                '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');
            """);
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        var connection = await db.ArrConnections.SingleAsync();
        Assert.Equal("key", connection.ApiKey);
        Assert.True(connection.Enabled);
        Assert.Null(connection.WebhookSecretFingerprint);
        Assert.Null(connection.RemotePathPrefix);
        Assert.Null(connection.LocalPathPrefix);
        Assert.Null(connection.WebhookLastReceivedAt);
        Assert.Null(connection.WebhookLastOutcome);
    }

    [Fact]
    public async Task Clear_diagnostic_captures_migration_deletes_saved_rows_and_leaves_tables_compatible_with_previous_release()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261202042125_AddMediaFileMp4TagRefusal");

        const string sessionId = "11111111-1111-1111-1111-111111111111";
        const string now = "2026-12-18T12:00:00+00:00";
        const string expires = "2026-12-18T13:00:00+00:00";
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO DiagnosticCaptureSessions
                (Id, StartedAt, ExpiresAt, IncludePaths, PersistAcrossRestart, Pinned, HasFailure,
                 RetentionDays, FailureRetentionDays, MaximumBytes, BytesStored, EventsStored, EventLimitReached)
            VALUES ('{sessionId}', '{now}', '{expires}', 0, 0, 0, 1, 7, 30, 4194304, 64, 1, 0);
            INSERT INTO DiagnosticWorkerReceipts (SessionId, WorkerId, LastUploadAt, DroppedEvents)
            VALUES ('{sessionId}', 1, '{now}', 0);
            INSERT INTO DiagnosticEvents
                (SessionId, Source, OccurredAt, ReceivedAt, JobId, Attempt, ReasonCode, CurrentStatus)
            VALUES ('{sessionId}', 'Server', '{now}', '{now}', 42, 1, 'Failure.Verification', 'Failed');
            """);

        await migrator.MigrateAsync("20261219183000_ClearDiagnosticCaptures");
        await migrator.MigrateAsync("20261219183000_ClearDiagnosticCaptures");

        Assert.Equal(0L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticCaptureSessions;"));
        Assert.Equal(0L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticWorkerReceipts;"));
        Assert.Equal(0L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticEvents;"));

        // Previous release (0.2.30) queries these tables on every worker check-in; verify the schema
        // stays intact and readable/writable at the 0.2.31 migration boundary.
        const string rollbackSession = "22222222-2222-2222-2222-222222222222";
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO DiagnosticCaptureSessions
                (Id, StartedAt, ExpiresAt, IncludePaths, PersistAcrossRestart, Pinned, HasFailure,
                 RetentionDays, FailureRetentionDays, MaximumBytes, BytesStored, EventsStored, EventLimitReached)
            VALUES ('{rollbackSession}', '{now}', '{expires}', 0, 0, 0, 0, 7, 30, 4194304, 0, 0, 0);
            INSERT INTO DiagnosticWorkerReceipts (SessionId, WorkerId, LastUploadAt, DroppedEvents)
            VALUES ('{rollbackSession}', 2, '{now}', 0);
            INSERT INTO DiagnosticEvents
                (SessionId, Source, OccurredAt, ReceivedAt, JobId, Attempt, ReasonCode, CurrentStatus)
            VALUES ('{rollbackSession}', 'Server', '{now}', '{now}', 99, 1, 'Job.StatusChanged', 'Queued');
            """);
        Assert.Equal(1L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticCaptureSessions;"));
        Assert.Equal(1L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticWorkerReceipts;"));
        Assert.Equal(1L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM DiagnosticEvents;"));
    }

    [Fact]
    public async Task Drop_diagnostic_capture_tables_migration_removes_legacy_tables_and_is_idempotent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite($"Data Source={_dbPath};Pooling=False").Options;
        await using var db = new OptimisarrDbContext(options);
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261202042125_AddMediaFileMp4TagRefusal");

        const string sessionId = "33333333-3333-3333-3333-333333333333";
        const string now = "2026-12-18T12:00:00+00:00";
        const string expires = "2026-12-18T13:00:00+00:00";
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO DiagnosticCaptureSessions
                (Id, StartedAt, ExpiresAt, IncludePaths, PersistAcrossRestart, Pinned, HasFailure,
                 RetentionDays, FailureRetentionDays, MaximumBytes, BytesStored, EventsStored, EventLimitReached)
            VALUES ('{sessionId}', '{now}', '{expires}', 0, 0, 0, 1, 7, 30, 4194304, 64, 1, 0);
            INSERT INTO DiagnosticWorkerReceipts (SessionId, WorkerId, LastUploadAt, DroppedEvents)
            VALUES ('{sessionId}', 1, '{now}', 0);
            INSERT INTO DiagnosticEvents
                (SessionId, Source, OccurredAt, ReceivedAt, JobId, Attempt, ReasonCode, CurrentStatus)
            VALUES ('{sessionId}', 'Server', '{now}', '{now}', 42, 1, 'Failure.Verification', 'Failed');
            """);

        await migrator.MigrateAsync();
        await migrator.MigrateAsync();

        Assert.Empty(await LegacyDiagnosticTablesAsync(db));
        Assert.Equal(0L, await ScalarInt64Async(db, """
            SELECT COUNT(*) FROM sqlite_master
            WHERE tbl_name IN ('DiagnosticCaptureSessions', 'DiagnosticWorkerReceipts', 'DiagnosticEvents');
            """));
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(0L, await ScalarInt64Async(db, "SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        Assert.Equal("ok", await ScalarStringAsync(db, "PRAGMA integrity_check;"));

        // Verify Down() recreates the tables cleanly if someone rolls back to 0.2.31, and re-applying Up()
        // succeeds even if one of the legacy tables was already absent.
        await migrator.MigrateAsync("20261219183000_ClearDiagnosticCaptures");
        Assert.Equal(
            ["DiagnosticCaptureSessions", "DiagnosticEvents", "DiagnosticWorkerReceipts"],
            await LegacyDiagnosticTablesAsync(db));
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"DiagnosticEvents\";");

        await migrator.MigrateAsync();
        await migrator.MigrateAsync();
        Assert.Empty(await LegacyDiagnosticTablesAsync(db));
    }

    private static async Task<List<string>> LegacyDiagnosticTablesAsync(OptimisarrDbContext db)
    {
        var tables = new List<string>();
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'table'
              AND name IN ('DiagnosticCaptureSessions', 'DiagnosticWorkerReceipts', 'DiagnosticEvents')
            ORDER BY name;
            """;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }
        return tables;
    }

    private static async Task<long> ScalarInt64Async(OptimisarrDbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<string?> ScalarStringAsync(OptimisarrDbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync())?.ToString();
    }
}
