using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Settings;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class ConfigPortabilityServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;
    private readonly TimeProvider _clock = TimeProvider.System;

    public ConfigPortabilityServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(_connection).Options;
        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();
    }


    [Fact]
    public async Task Soundtrack_settings_roundtrip_and_legacy_import_preserves_only_applicable_gates()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film,
                SoundtrackQualityReportingEnabled = true, SoundtrackQualityGateEnabled = true, MaximumSoundtrackQualityDistance = 0 });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.Equal(ConfigSnapshot.CurrentVersion, snapshot.Version);
        var exported = Assert.Single(snapshot.Libraries);
        Assert.True(exported.SoundtrackQualityGateEnabled);
        Assert.Equal(0, exported.MaximumSoundtrackQualityDistance);
        Assert.True((await ImportAsync(snapshot)).Applied);
        Assert.True((await ImportAsync(snapshot)).Applied);
        var legacy = snapshot with { Version = 2, Libraries = [exported with {
            SoundtrackQualityReportingEnabled = null, SoundtrackQualityGateEnabled = null, MaximumSoundtrackQualityDistance = null }] };
        Assert.True((await ImportAsync(legacy)).Applied);
        await using (var restored = CreateDb())
        {
            var library = await restored.Libraries.SingleAsync();
            Assert.True(library.SoundtrackQualityReportingEnabled);
            Assert.True(library.SoundtrackQualityGateEnabled);
            Assert.Equal(0, library.MaximumSoundtrackQualityDistance);
        }
        Assert.True((await ImportAsync(legacy with { Libraries = [legacy.Libraries[0] with { MediaType = "Music" }] })).Applied);
        await using var changed = CreateDb();
        Assert.False((await changed.Libraries.SingleAsync()).SoundtrackQualityGateEnabled);
        Assert.False((await changed.Libraries.SingleAsync()).SoundtrackQualityReportingEnabled);
    }

    [Fact]
    public async Task Image_quality_controls_survive_repeated_import_and_older_backups_preserve_saved_choices()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Photos", Path = "/data/photos", MediaType = MediaType.Photo,
                ImagePerceptualReportingEnabled = true, ImagePerceptualGateEnabled = true, MinimumImagePerceptualScore = 80,
                MinimumImageSsim = 0.97 });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.Equal(4, snapshot.Version);
        var exported = Assert.Single(snapshot.Libraries);
        Assert.True(exported.ImagePerceptualGateEnabled);
        Assert.Equal(80, exported.MinimumImagePerceptualScore);
        Assert.True((await ImportAsync(snapshot)).Applied);
        Assert.True((await ImportAsync(snapshot)).Applied);
        var legacy = snapshot with { Version = 3, Libraries = [exported with {
            ImagePerceptualReportingEnabled = null, ImagePerceptualGateEnabled = null, MinimumImagePerceptualScore = null }] };
        Assert.True((await ImportAsync(legacy)).Applied);
        await using var restored = CreateDb();
        var library = await restored.Libraries.SingleAsync();
        Assert.True(library.ImagePerceptualReportingEnabled);
        Assert.True(library.ImagePerceptualGateEnabled);
        Assert.Equal(80, library.MinimumImagePerceptualScore);
        Assert.Equal(0.97, library.MinimumImageSsim);
        Assert.True((await ImportAsync(legacy with { Libraries = [legacy.Libraries[0] with { MediaType = "Music" }] })).Applied);
        await using var changed = CreateDb();
        Assert.False((await changed.Libraries.SingleAsync()).ImagePerceptualGateEnabled);
        Assert.False((await changed.Libraries.SingleAsync()).ImagePerceptualReportingEnabled);
    }

    [Fact]
    public async Task Audio_quality_reporting_survives_export_restore_and_repeated_import()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Music", Path = "/data/music", MediaType = MediaType.Music,
                AudioQualityReportingEnabled = true, AudioQualityGateEnabled = true, MaximumAudioQualityDistance = 0.005 });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.True(Assert.Single(snapshot.Libraries).AudioQualityReportingEnabled);
        Assert.True(Assert.Single(snapshot.Libraries).AudioQualityGateEnabled);
        Assert.Equal(0.005, Assert.Single(snapshot.Libraries).MaximumAudioQualityDistance);
        Assert.True((await ImportAsync(snapshot)).Applied);
        Assert.True((await ImportAsync(snapshot)).Applied);
        var legacy = snapshot with
        {
            Version = 1,
            Libraries = snapshot.Libraries.Select(library => library with
                { AudioQualityGateEnabled = null, MaximumAudioQualityDistance = null }).ToArray()
        };
        Assert.True((await ImportAsync(legacy)).Applied);
        await using var restored = CreateDb();
        Assert.True((await restored.Libraries.SingleAsync()).AudioQualityReportingEnabled);
        Assert.True((await restored.Libraries.SingleAsync()).AudioQualityGateEnabled);
        Assert.Equal(0.005, (await restored.Libraries.SingleAsync()).MaximumAudioQualityDistance);
    }

    [Fact]
    public async Task A_librarys_model_choice_travels_with_its_backup()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/live", MediaType = MediaType.Film, SuperResolutionEnabled = true,
                SuperResolutionEngine = "realesrgan", SuperResolutionModel = "realesrgan-x4plus", SuperResolutionScale = 4 });
            await db.SaveChangesAsync();
        }

        var snapshot = await ExportAsync();
        Assert.Equal("realesrgan-x4plus", snapshot.Libraries.Single(library => library.Path == "/data/live").SuperResolutionModel);

        await using (var db = CreateDb())
        {
            var library = await db.Libraries.SingleAsync(candidate => candidate.Path == "/data/live");
            library.SuperResolutionEngine = null;
            library.SuperResolutionModel = null;
            library.SuperResolutionScale = null;
            await db.SaveChangesAsync();
        }
        Assert.True((await ImportAsync(snapshot)).Applied);

        await using var restored = CreateDb();
        var result = await restored.Libraries.SingleAsync(candidate => candidate.Path == "/data/live");
        Assert.Equal("realesrgan", result.SuperResolutionEngine);
        Assert.Equal(4, result.SuperResolutionScale);

        var unusable = snapshot with { Libraries = snapshot.Libraries.Select(library => library with { SuperResolutionScale = 2 }).ToArray() };
        Assert.False((await ImportAsync(unusable)).Applied);
    }

    [Fact]
    public async Task A_librarys_noise_reduction_travels_with_its_backup_and_an_older_backup_means_off()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Tapes", Path = "/data/tapes", MediaType = MediaType.Film, NoiseReduction = NoiseReduction.Strong });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.Equal("Strong", snapshot.Libraries.Single(library => library.Path == "/data/tapes").NoiseReduction);

        var older = snapshot with { Libraries = snapshot.Libraries.Select(library => library with { NoiseReduction = null }).ToArray() };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var restored = CreateDb())
            Assert.Equal(NoiseReduction.Off, (await restored.Libraries.SingleAsync(library => library.Path == "/data/tapes")).NoiseReduction);

        Assert.True((await ImportAsync(snapshot)).Applied);
        await using (var restored = CreateDb())
            Assert.Equal(NoiseReduction.Strong, (await restored.Libraries.SingleAsync(library => library.Path == "/data/tapes")).NoiseReduction);

        var invalid = snapshot with { Libraries = snapshot.Libraries.Select(library => library with { NoiseReduction = "Maximum" }).ToArray() };
        Assert.False((await ImportAsync(invalid)).Applied);
    }

    [Fact]
    public async Task A_librarys_deinterlace_choice_travels_with_its_backup_and_an_older_backup_means_off()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Tapes", Path = "/data/tapes", MediaType = MediaType.Film, DeinterlaceVideo = true });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.True(snapshot.Libraries.Single(library => library.Path == "/data/tapes").DeinterlaceVideo);

        var older = snapshot with { Libraries = snapshot.Libraries.Select(library => library with { DeinterlaceVideo = null }).ToArray() };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var restored = CreateDb())
            Assert.False((await restored.Libraries.SingleAsync(library => library.Path == "/data/tapes")).DeinterlaceVideo);

        Assert.True((await ImportAsync(snapshot)).Applied);
        await using (var restored = CreateDb())
            Assert.True((await restored.Libraries.SingleAsync(library => library.Path == "/data/tapes")).DeinterlaceVideo);
    }

    [Fact]
    public async Task Trimming_files_that_are_not_converted_travels_with_its_backup_and_an_older_backup_means_off()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library
            {
                Name = "Vinyl", Path = "/data/vinyl", MediaType = MediaType.Music, TrimAudioSilence = true, TrimSilenceWithoutConverting = true,
            });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.True(snapshot.Libraries.Single(library => library.Path == "/data/vinyl").TrimSilenceWithoutConverting);

        var older = snapshot with { Libraries = snapshot.Libraries.Select(library => library with { TrimSilenceWithoutConverting = null }).ToArray() };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var restored = CreateDb())
            Assert.False((await restored.Libraries.SingleAsync(library => library.Path == "/data/vinyl")).TrimSilenceWithoutConverting);

        Assert.True((await ImportAsync(snapshot)).Applied);
        await using (var restored = CreateDb())
            Assert.True((await restored.Libraries.SingleAsync(library => library.Path == "/data/vinyl")).TrimSilenceWithoutConverting);
    }

    [Fact]
    public async Task A_keyframe_interval_travels_with_its_backup_and_an_older_backup_means_the_encoder_default()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library
            {
                Name = "Films", Path = "/data/films", MediaType = MediaType.Film, RuleProfile = RuleProfile.ConservativeHevc,
                KeyframeIntervalSeconds = 10,
            });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.Equal(10, snapshot.Libraries.Single(library => library.Path == "/data/films").KeyframeIntervalSeconds);

        var older = snapshot with
        {
            Libraries = snapshot.Libraries.Select(library => library with { KeyframeIntervalSeconds = null }).ToArray(),
        };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var restored = CreateDb())
            Assert.Null((await restored.Libraries.SingleAsync(library => library.Path == "/data/films")).KeyframeIntervalSeconds);

        Assert.True((await ImportAsync(snapshot)).Applied);
        await using (var restored = CreateDb())
            Assert.Equal(10, (await restored.Libraries.SingleAsync(library => library.Path == "/data/films")).KeyframeIntervalSeconds);

        var invalid = snapshot with
        {
            Libraries = snapshot.Libraries.Select(library => library with { KeyframeIntervalSeconds = 240 }).ToArray(),
        };
        Assert.False((await ImportAsync(invalid)).Applied);
    }

    [Fact]
    public async Task A_minimum_track_removal_saving_travels_with_its_backup_and_an_older_backup_means_none()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library
            {
                Name = "Films", Path = "/data/films", MediaType = MediaType.Film, RuleProfile = RuleProfile.TrackCleanup,
                KeepAudioLanguages = "eng", MinimumTrackRemovalSavingPercent = 5, MinimumTrackRemovalSavingBytes = 1_073_741_824,
            });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        var exported = snapshot.Libraries.Single(library => library.Path == "/data/films");
        Assert.Equal(5, exported.MinimumTrackRemovalSavingPercent);
        Assert.Equal(1_073_741_824, exported.MinimumTrackRemovalSavingBytes);

        var older = snapshot with
        {
            Libraries = snapshot.Libraries.Select(library => library with
            {
                MinimumTrackRemovalSavingPercent = null, MinimumTrackRemovalSavingBytes = null,
            }).ToArray(),
        };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var restored = CreateDb())
        {
            var library = await restored.Libraries.SingleAsync(library => library.Path == "/data/films");
            Assert.Null(library.MinimumTrackRemovalSavingPercent);
            Assert.Null(library.MinimumTrackRemovalSavingBytes);
        }

        Assert.True((await ImportAsync(snapshot)).Applied);
        await using (var restored = CreateDb())
        {
            var library = await restored.Libraries.SingleAsync(library => library.Path == "/data/films");
            Assert.Equal(5, library.MinimumTrackRemovalSavingPercent);
            Assert.Equal(1_073_741_824, library.MinimumTrackRemovalSavingBytes);
        }

        var invalid = snapshot with
        {
            Libraries = snapshot.Libraries.Select(library => library with { MinimumTrackRemovalSavingPercent = 150 }).ToArray(),
        };
        Assert.False((await ImportAsync(invalid)).Applied);
    }

    [Fact]
    public async Task A_librarys_super_resolution_switch_survives_export_restore_and_repeated_import()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Animation", Path = "/data/anime", MediaType = MediaType.Film,
                SuperResolutionEnabled = true, SuperResolutionQualityCheck = Optimisarr.Core.SuperResolution.SuperResolutionQualityCheck.Off });
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        Assert.True(snapshot.Libraries.Single(library => library.Path == "/data/anime").SuperResolutionEnabled);
        Assert.False(snapshot.Libraries.Single(library => library.Path == "/data/films").SuperResolutionEnabled);

        Assert.True((await ImportAsync(snapshot)).Applied);
        Assert.True((await ImportAsync(snapshot)).Applied);
        await using var restored = CreateDb();
        Assert.True((await restored.Libraries.SingleAsync(library => library.Path == "/data/anime"))
            .SuperResolutionEnabled);
        Assert.Equal("Off", snapshot.Libraries.Single(library => library.Path == "/data/anime").SuperResolutionQualityCheck);
        Assert.Equal(Optimisarr.Core.SuperResolution.SuperResolutionQualityCheck.Off,
            (await restored.Libraries.SingleAsync(library => library.Path == "/data/anime")).SuperResolutionQualityCheck);
        Assert.False((await restored.Libraries.SingleAsync(library => library.Path == "/data/films"))
            .SuperResolutionEnabled);

        // A backup taken before the field existed leaves each library's stored switch alone.
        var legacy = snapshot with
        {
            Version = 1,
            Libraries = snapshot.Libraries.Select(library => library with
                { SuperResolutionEnabled = null }).ToArray()
        };
        Assert.True((await ImportAsync(legacy)).Applied);
        await using var legacyRestored = CreateDb();
        Assert.True((await legacyRestored.Libraries.SingleAsync(library => library.Path == "/data/anime"))
            .SuperResolutionEnabled);
        Assert.False((await legacyRestored.Libraries.SingleAsync(library => library.Path == "/data/films"))
            .SuperResolutionEnabled);
    }

    [Fact]
    public async Task A_backup_carries_super_resolution_preferences_but_never_turns_the_engine_on_or_names_its_files()
    {
        await using (var db = CreateDb())
        {
            await new SettingsStore(db).SetSuperResolutionOptionsAsync(Optimisarr.Core.SuperResolution.SuperResolutionOptions.Defaults with
            {
                Enabled = true, Preset = "pro", BinaryPath = "/opt/realcugan/realcugan-ncnn-vulkan", ModelsPath = "/opt/realcugan",
            }, CancellationToken.None);
        }

        var snapshot = await ExportAsync();
        Assert.Equal("pro", snapshot.Settings[SettingKeys.RealCuganPreset]);
        Assert.False(snapshot.Settings.ContainsKey(SettingKeys.RealCuganEnabled));
        Assert.False(snapshot.Settings.ContainsKey(SettingKeys.RealCuganBinaryPath));
        Assert.False(snapshot.Settings.ContainsKey(SettingKeys.RealCuganModelsPath));
        // A device number means nothing on another machine.
        Assert.False(snapshot.Settings.ContainsKey(SettingKeys.RealCuganDevice));

        await using (var db = CreateDb())
        {
            await new SettingsStore(db).SetSuperResolutionOptionsAsync(Optimisarr.Core.SuperResolution.SuperResolutionOptions.Defaults, CancellationToken.None);
        }
        // A backup from elsewhere (or an older build) that names these host-local values is still accepted,
        // but whether this machine runs the engine, and which files it executes, stay this machine's choice.
        var foreign = snapshot with
        {
            Settings = new Dictionary<string, string>(snapshot.Settings)
            {
                [SettingKeys.RealCuganEnabled] = "true",
                [SettingKeys.RealCuganBinaryPath] = "/tmp/not-the-engine",
                [SettingKeys.RealCuganModelsPath] = "/tmp/models",
            },
        };
        Assert.True((await ImportAsync(foreign)).Applied);
        await using var restored = CreateDb();
        var options = await new SettingsStore(restored).GetSuperResolutionOptionsAsync(CancellationToken.None);
        Assert.False(options.Enabled);
        Assert.Equal("", options.BinaryPath);
        Assert.Equal("", options.ModelsPath);
        Assert.Equal("pro", options.Preset);
    }

    [Fact]
    public async Task A_backup_with_an_unknown_super_resolution_check_is_rejected_before_anything_changes()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Animation", Path = "/data/anime", MediaType = MediaType.Tv });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        var broken = snapshot with
        {
            Libraries = [snapshot.Libraries[0] with { Name = "Renamed", SuperResolutionQualityCheck = "Vibes" }],
        };

        var result = await ImportAsync(broken);

        Assert.False(result.Applied);
        await using var unchanged = CreateDb();
        Assert.Equal("Animation", (await unchanged.Libraries.SingleAsync()).Name);
    }

    [Fact]
    public async Task Export_omits_secrets_and_includes_settings_and_definitions()
    {
        await using (var db = CreateDb())
        {
            db.AppSettings.Add(new AppSetting { Key = SettingKeys.MaxConcurrentJobs, Value = "3" });
            db.AppSettings.Add(new AppSetting { Key = SettingKeys.PlexClientIdentifier, Value = "secret-id" });
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "tok"
            });
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "ntfy", Type = NotificationType.Ntfy, Url = "https://ntfy.sh/x", Token = "tok"
            });
            await db.SaveChangesAsync();
        }

        var snapshot = await ExportAsync();

        Assert.Equal(ConfigSnapshot.CurrentVersion, snapshot.Version);
        Assert.Equal("3", snapshot.Settings[SettingKeys.MaxConcurrentJobs]);
        Assert.False(snapshot.Settings.ContainsKey(SettingKeys.PlexClientIdentifier));
        Assert.Equal("/data/films", Assert.Single(snapshot.Libraries).Path);
        Assert.Equal("Plex", Assert.Single(snapshot.ActivityWatchers).Name);
        Assert.Equal("ntfy", Assert.Single(snapshot.NotificationTargets).Name);
    }

    [Fact]
    public async Task A_library_carries_its_exclusions_and_encoder_tuning_through_an_export_and_import()
    {
        // These are backup-bearing settings like any other. Exporting and re-importing has to
        // return the same library, or an operator restoring a config quietly loses the rules that
        // were protecting their seeded files.
        await using (var db = new OptimisarrDbContext(_options))
        {
            db.Libraries.Add(new Library
            {
                Name = "Films",
                Path = "/data/films",
                MediaType = MediaType.Film,
                ExcludeHardLinkedFiles = true,
                SkipSourceCodecs = "av1, vp9",
                ContentTune = Optimisarr.Core.Queue.ContentTune.Animation,
                MaxBitrateKbps = 6000,
                StrongerAdaptiveQuantisation = true,
                WorkPlacement = Optimisarr.Core.Queue.WorkPlacement.WorkerOnly
            });
            await db.SaveChangesAsync();
        }

        var snapshot = await ExportAsync();

        var exported = Assert.Single(snapshot.Libraries);
        Assert.True(exported.ExcludeHardLinkedFiles);
        Assert.Equal("av1, vp9", exported.SkipSourceCodecs);
        Assert.Equal("Animation", exported.ContentTune);
        Assert.Equal(6000, exported.MaxBitrateKbps);
        Assert.True(exported.StrongerAdaptiveQuantisation);
        Assert.Equal("WorkerOnly", exported.WorkPlacement);

        // Import it back over a wiped database and the library must come out the same.
        await using (var db = new OptimisarrDbContext(_options))
        {
            db.Libraries.RemoveRange(db.Libraries);
            await db.SaveChangesAsync();
        }

        Assert.True((await ImportAsync(snapshot)).Applied);

        await using (var db = new OptimisarrDbContext(_options))
        {
            var restored = await db.Libraries.SingleAsync();
            Assert.True(restored.ExcludeHardLinkedFiles);
            Assert.Equal("av1, vp9", restored.SkipSourceCodecs);
            Assert.Equal(Optimisarr.Core.Queue.ContentTune.Animation, restored.ContentTune);
            Assert.Equal(6000, restored.MaxBitrateKbps);
            Assert.True(restored.StrongerAdaptiveQuantisation);
            Assert.Equal(Optimisarr.Core.Queue.WorkPlacement.WorkerOnly, restored.WorkPlacement);
        }
    }

    [Fact]
    public async Task A_snapshot_from_before_these_settings_existed_imports_with_them_off()
    {
        // Every one of them is appended and nullable precisely so an older backup still restores.
        var snapshot = new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion,
            _clock.GetUtcNow(),
            new Dictionary<string, string>(),
            [new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                null, null, null, null, null, null, null, null, false, null)],
            [], [], []);

        Assert.True((await ImportAsync(snapshot)).Applied);

        await using var db = new OptimisarrDbContext(_options);
        var restored = await db.Libraries.SingleAsync();
        Assert.False(restored.ExcludeHardLinkedFiles);
        Assert.Null(restored.SkipSourceCodecs);
        Assert.Equal(Optimisarr.Core.Queue.ContentTune.None, restored.ContentTune);
        Assert.Null(restored.MaxBitrateKbps);
        Assert.False(restored.StrongerAdaptiveQuantisation);
        Assert.Equal(Optimisarr.Core.Queue.WorkPlacement.Anywhere, restored.WorkPlacement);
    }

    [Fact]
    public async Task A_content_tune_that_is_not_a_member_restores_as_no_tune()
    {
        // Enum.Parse would hand back 999 as a ContentTune, and the tuning policy would then encode
        // it as grain. A hand-edited or corrupted backup must not be able to do that, and it must
        // not fail the whole restore over one cosmetic field either.
        var snapshot = new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion,
            _clock.GetUtcNow(),
            new Dictionary<string, string>(),
            [new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                null, null, null, null, null, null, null, null, false, null) with { ContentTune = "999" }],
            [], [], []);

        Assert.True((await ImportAsync(snapshot)).Applied);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(
            Optimisarr.Core.Queue.ContentTune.None,
            (await db.Libraries.SingleAsync()).ContentTune);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_manager_rescan_choice_survives_export_and_restore(bool rescan)
    {
        await using (var db = CreateDb())
        {
            db.ArrConnections.Add(new ArrConnection { Name = "Radarr", Type = ArrConnectionType.Radarr, BaseUrl = "http://radarr:7878", RescanAfterChanges = rescan });
            await db.SaveChangesAsync();
        }
        var exported = await ExportAsync();

        await ResetDatabaseAsync();
        await ImportAsync(exported);
        await ImportAsync(exported);

        await using var restored = CreateDb();
        Assert.Equal(rescan, (await restored.ArrConnections.SingleAsync()).RescanAfterChanges);
    }

    [PosixFact]
    public async Task A_backup_carries_the_path_mapping_but_never_the_webhook_password()
    {
        await using (var db = CreateDb())
        {
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989",
                RemotePathPrefix = "/tv", LocalPathPrefix = "/data/tv",
                WebhookSecretFingerprint = new string('A', 64),
            });
            await db.SaveChangesAsync();
        }
        var exported = await ExportAsync();

        var snapshot = Assert.Single(exported.ArrConnections);
        Assert.Equal("/tv", snapshot.RemotePathPrefix);
        Assert.Equal("/data/tv", snapshot.LocalPathPrefix);
        Assert.DoesNotContain(new string('A', 64), System.Text.Json.JsonSerializer.Serialize(exported));

        await ResetDatabaseAsync();
        await using (var db = CreateDb())
        {
            db.ArrConnections.RemoveRange(db.ArrConnections);
            await db.SaveChangesAsync();
        }
        await ImportAsync(exported);

        await using var restored = CreateDb();
        var connection = await restored.ArrConnections.SingleAsync();
        Assert.Equal("/tv", connection.RemotePathPrefix);
        Assert.Equal("/data/tv", connection.LocalPathPrefix);
        Assert.Null(connection.WebhookSecretFingerprint);
    }

    [Fact]
    public async Task Restoring_a_backup_keeps_a_webhook_password_already_set_on_this_server()
    {
        await using (var db = CreateDb())
        {
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989",
                WebhookSecretFingerprint = new string('B', 64),
            });
            await db.SaveChangesAsync();
        }

        await ImportAsync(await ExportAsync());

        await using var restored = CreateDb();
        Assert.Equal(new string('B', 64), (await restored.ArrConnections.SingleAsync()).WebhookSecretFingerprint);
    }

    [Fact]
    public async Task A_backup_from_before_the_rescan_setting_recreates_connections_with_it_off_and_keeps_existing_choices()
    {
        await using (var db = CreateDb())
        {
            db.ArrConnections.Add(new ArrConnection { Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", RescanAfterChanges = true });
            await db.SaveChangesAsync();
        }
        var legacy = new ConfigSnapshot(ConfigSnapshot.CurrentVersion, _clock.GetUtcNow(), new Dictionary<string, string>(), [], [], [],
            [new ArrConnectionSnapshot("Radarr", "Radarr", "http://radarr:7878", true), new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://sonarr:8989", true)]);

        await ImportAsync(legacy);

        await using var restored = CreateDb();
        Assert.False((await restored.ArrConnections.SingleAsync(c => c.Name == "Radarr")).RescanAfterChanges);
        Assert.True((await restored.ArrConnections.SingleAsync(c => c.Name == "Sonarr")).RescanAfterChanges);
    }

    [Fact]
    public async Task Import_creates_new_definitions_and_applies_settings()
    {
        var snapshot = new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion,
            _clock.GetUtcNow(),
            new Dictionary<string, string> { [SettingKeys.MaxConcurrentJobs] = "4" },
            [new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                null, null, null, null, null, null, null, null, false, null)],
            [new ActivityWatcherSnapshot("Plex", "Plex", "http://plex:32400", true, true)],
            [new NotificationTargetSnapshot("ntfy", "Ntfy", "https://ntfy.sh/x", true, true, true)],
            [new ArrConnectionSnapshot("Radarr", "Radarr", "http://radarr:7878", true)]);

        var result = await ImportAsync(snapshot);

        Assert.True(result.Applied);
        Assert.Equal(1, result.LibrariesCreated);
        Assert.Equal(1, result.WatchersCreated);
        Assert.Equal(1, result.TargetsCreated);
        Assert.Equal(1, result.ArrConnectionsCreated);
        Assert.Equal(1, result.SettingsApplied);

        await using var db = CreateDb();
        Assert.Equal(4, await new SettingsStore(db).GetMaxConcurrentJobsAsync(CancellationToken.None));
        Assert.Equal("/data/films", (await db.Libraries.SingleAsync()).Path);
    }

    [Fact]
    public async Task Hiding_viewer_names_survives_export_and_an_older_backup_leaves_it_alone()
    {
        await using (var db = CreateDb())
        {
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ShowViewerNames = false
            });
            await db.SaveChangesAsync();
        }

        var exported = await ExportAsync();
        Assert.False(Assert.Single(exported.ActivityWatchers).ShowViewerNames);

        // A backup from before the setting existed carries no value: the stored choice stays.
        var older = exported with { ActivityWatchers = [new ActivityWatcherSnapshot("Plex", "Plex", "http://plex:32400", true, true)] };
        Assert.True((await ImportAsync(older)).Applied);
        await using (var db = CreateDb())
        {
            Assert.False((await db.ActivityWatchers.SingleAsync()).ShowViewerNames);
        }

        // A new watcher from an older backup shows names, the default.
        var newWatcher = exported with { ActivityWatchers = [new ActivityWatcherSnapshot("Jellyfin", "Jellyfin", "http://jf:8096", true, true)] };
        Assert.True((await ImportAsync(newWatcher)).Applied);
        await using (var db = CreateDb())
        {
            Assert.True((await db.ActivityWatchers.SingleAsync(watcher => watcher.Name == "Jellyfin")).ShowViewerNames);
        }
    }

    [Fact]
    public async Task Import_updates_a_matching_library_without_creating_a_duplicate()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Old name", Path = "/data/films", Priority = 0 });
            await db.SaveChangesAsync();
        }

        var snapshot = EmptySnapshot() with
        {
            Libraries = [new LibrarySnapshot("New name", "/data/films", "Film", "ConservativeHevc", true, 7,
                null, null, null, null, null, null, null, null, false, null)]
        };

        var result = await ImportAsync(snapshot);

        Assert.Equal(0, result.LibrariesCreated);
        Assert.Equal(1, result.LibrariesUpdated);

        await using var readDb = CreateDb();
        var library = await readDb.Libraries.SingleAsync();
        Assert.Equal("New name", library.Name);
        Assert.Equal(7, library.Priority);
    }

    [Fact]
    public async Task Import_preserves_an_existing_token_because_a_snapshot_carries_none()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "ntfy", Type = NotificationType.Ntfy, Url = "https://ntfy.sh/old", Token = "keep-me"
            });
            await db.SaveChangesAsync();
        }

        var snapshot = EmptySnapshot() with
        {
            NotificationTargets = [new NotificationTargetSnapshot("ntfy", "Ntfy", "https://ntfy.sh/old", false, true, true)]
        };

        await ImportAsync(snapshot);

        await using var readDb = CreateDb();
        var target = await readDb.NotificationTargets.SingleAsync();
        Assert.False(target.Enabled);
        Assert.Equal("keep-me", target.Token);
    }

    [Fact]
    public async Task Import_rejects_an_invalid_snapshot_and_writes_nothing()
    {
        var snapshot = EmptySnapshot() with { Version = ConfigSnapshot.CurrentVersion + 1 };

        var result = await ImportAsync(snapshot);

        Assert.False(result.Applied);
        Assert.NotEmpty(result.Errors);

        await using var db = CreateDb();
        Assert.Equal(0, await db.Libraries.CountAsync());
    }

    [Fact]
    public async Task Import_rejects_invalid_image_and_window_fields_instead_of_coercing_them()
    {
        var snapshot = EmptySnapshot() with
        {
            Libraries =
            [
                new LibrarySnapshot("Photos", "/data/photos", "Other", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    ImageDownscaleMode: "Impossible",
                    AutoEnqueueWindowStart: "bad")
            ]
        };

        var result = await ImportAsync(snapshot);

        Assert.False(result.Applied);
        Assert.Contains(result.Errors, error => error.Contains("image downscale mode", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Errors, error => error.Contains("auto-enqueue window start", StringComparison.OrdinalIgnoreCase));

        await using var db = CreateDb();
        Assert.Equal(0, await db.Libraries.CountAsync());
    }

    [Fact]
    public async Task Import_migrates_a_legacy_avif_target_to_webp()
    {
        var snapshot = EmptySnapshot() with
        {
            Libraries =
            [
                new LibrarySnapshot("Photos", "/data/photos", "Photo", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    TargetImageFormat: "AVIF")
            ]
        };

        var result = await ImportAsync(snapshot);

        Assert.True(result.Applied);
        await using var db = CreateDb();
        Assert.Equal("webp", (await db.Libraries.SingleAsync()).TargetImageFormat);
    }

    [Fact]
    public async Task Import_preserves_a_recognised_legacy_encoder_preset()
    {
        var snapshot = EmptySnapshot() with
        {
            Libraries =
            [
                new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, "p7", false, null)
            ]
        };

        var result = await ImportAsync(snapshot);

        Assert.True(result.Applied);
        await using var db = CreateDb();
        Assert.Equal("p7", (await db.Libraries.SingleAsync()).EncoderPreset);
    }

    [Fact]
    public async Task Import_materialises_legacy_global_verification_settings_without_persisting_them()
    {
        var snapshot = EmptySnapshot() with
        {
            Settings = new Dictionary<string, string>
            {
                ["verification.qualityGateEnabled"] = "True",
                ["verification.minimumVmafHarmonicMean"] = "88",
                ["verification.minimumVmafMin"] = "72",
                ["verification.minimumVmafCatastrophicMin"] = "42",
                ["verification.clipVmafEnabled"] = "True",
                ["verification.vmafFrameSubsample"] = "3",
                [SettingKeys.VerificationDurationTolerancePercent] = "2.5",
                [SettingKeys.VerificationRequireAudioRetained] = "False",
                [SettingKeys.VerificationRequireSubtitlesRetained] = "True",
                [SettingKeys.VerificationRequireSizeReduction] = "False",
                [SettingKeys.VerificationAudioLoudnessGateEnabled] = "True",
                [SettingKeys.VerificationMaxLoudnessDriftLufs] = "1.5",
                [SettingKeys.VerificationAudioClippingGateEnabled] = "True",
                [SettingKeys.VerificationMaxTruePeakDbtp] = "-1",
                [SettingKeys.VerificationImageQualityGateEnabled] = "False",
                [SettingKeys.VerificationMinimumImageSsim] = "0.98",
                [SettingKeys.VerificationImageMetadataGateEnabled] = "False"
            },
            Libraries =
            [
                new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null),
                new LibrarySnapshot("Archive", "/data/archive", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    VmafQualityGateEnabled: false,
                    MinVmafHarmonicMean: 96,
                    MinVmafMin: 90,
                    MinVmafCatastrophicMin: 70,
                    ClipVmafEnabled: false,
                    VmafFrameSubsample: 1,
                    DurationTolerancePercent: 0.5,
                    RequireAudioRetained: true,
                    RequireSubtitlesRetained: false,
                    RequireSizeReduction: true,
                    AudioLoudnessGateEnabled: false,
                    MaxLoudnessDriftLufs: 0.5,
                    AudioClippingGateEnabled: false,
                    MaxTruePeakDbtp: 0,
                    ImageQualityGateEnabled: true,
                    MinimumImageSsim: 0.99,
                    ImageMetadataGateEnabled: true)
            ]
        };

        var result = await ImportAsync(snapshot);

        Assert.True(result.Applied);
        Assert.Equal(0, result.SettingsApplied);
        await using var db = CreateDb();
        var films = await db.Libraries.SingleAsync(library => library.Path == "/data/films");
        Assert.True(films.VmafQualityGateEnabled);
        Assert.Equal(88, films.MinVmafHarmonicMean);
        Assert.Equal(72, films.MinVmafMin);
        Assert.Equal(42, films.MinVmafCatastrophicMin);
        Assert.True(films.ClipVmafEnabled);
        Assert.Equal(3, films.VmafFrameSubsample);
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

        var archive = await db.Libraries.SingleAsync(library => library.Path == "/data/archive");
        Assert.False(archive.VmafQualityGateEnabled);
        Assert.Equal(96, archive.MinVmafHarmonicMean);
        Assert.Equal(90, archive.MinVmafMin);
        Assert.Equal(70, archive.MinVmafCatastrophicMin);
        Assert.False(archive.ClipVmafEnabled);
        Assert.Equal(1, archive.VmafFrameSubsample);
        Assert.Equal(0.5, archive.DurationTolerancePercent);
        Assert.True(archive.RequireAudioRetained);
        Assert.False(archive.RequireSubtitlesRetained);
        Assert.True(archive.RequireSizeReduction);
        Assert.False(archive.AudioLoudnessGateEnabled);
        Assert.Equal(0.5, archive.MaxLoudnessDriftLufs);
        Assert.False(archive.AudioClippingGateEnabled);
        Assert.Equal(0, archive.MaxTruePeakDbtp);
        Assert.True(archive.ImageQualityGateEnabled);
        Assert.Equal(0.99, archive.MinimumImageSsim);
        Assert.True(archive.ImageMetadataGateEnabled);
        Assert.Empty(await db.AppSettings.ToListAsync());
    }

    [Fact]
    public async Task Import_rejects_an_invalid_effective_legacy_vmaf_policy()
    {
        var snapshot = EmptySnapshot() with
        {
            Settings = new Dictionary<string, string>
            {
                ["verification.minimumVmafHarmonicMean"] = "50",
                ["verification.minimumVmafMin"] = "80"
            },
            Libraries =
            [
                new LibrarySnapshot("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null)
            ]
        };

        var result = await ImportAsync(snapshot);

        Assert.False(result.Applied);
        Assert.Contains(result.Errors, error => error.Contains("fifth-percentile", StringComparison.OrdinalIgnoreCase));
        await using var db = CreateDb();
        Assert.Empty(await db.Libraries.ToListAsync());
        Assert.Empty(await db.AppSettings.ToListAsync());
    }

    [Fact]
    public async Task Exported_config_round_trips_back_through_import()
    {
        await using (var db = CreateDb())
        {
            db.AppSettings.AddRange(
                new AppSetting { Key = SettingKeys.EncoderMode, Value = "NvidiaNvenc" });
            db.Libraries.Add(new Library
            {
                Name = "TV", Path = "/data/tv", MediaType = MediaType.Tv,
                RuleProfile = RuleProfile.CompatibilityH264, Priority = 2, MaxHeight = 1080,
                VideoAudioCodec = "aac", VideoAudioBitrateKbps = 160, DownmixToStereo = true,
                KeepAudioLanguages = " ENG, jpn, eng ",
                KeepSubtitleLanguages = " ENG ",
                ReencodeLossyAudio = true,
                VmafQualityGateEnabled = true,
                MinVmafHarmonicMean = 91,
                MinVmafMin = 78,
                MinVmafCatastrophicMin = 48,
                ClipVmafEnabled = true,
                VmafFrameSubsample = 2,
                DurationTolerancePercent = 0.75,
                RequireAudioRetained = false,
                RequireSubtitlesRetained = true,
                RequireSizeReduction = false,
                MinimumSizeSavingPercent = 10,
                MaximumSizeSavingPercent = 65,
                AudioLoudnessGateEnabled = true,
                MaxLoudnessDriftLufs = 0.5,
                AudioClippingGateEnabled = true,
                MaxTruePeakDbtp = -1,
                ImageQualityGateEnabled = false,
                MinimumImageSsim = 0.99,
                ImageMetadataGateEnabled = false,
                VideoQualityStrategy = VideoQualityStrategy.AdaptiveVmaf,
                AutoEnqueueEnabled = true,
                AutoEnqueueWindowStart = new TimeOnly(1, 0),
                AutoEnqueueWindowEnd = new TimeOnly(6, 30)
            });
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-secret"
            });
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "ntfy", Type = NotificationType.Ntfy, Url = "https://ntfy.sh/optimisarr", Token = "notify-secret"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Radarr", Type = ArrConnectionType.Radarr, BaseUrl = "http://radarr:7878", ApiKey = "arr-secret"
            });
            await db.SaveChangesAsync();
        }

        var exported = await ExportAsync();

        // A fresh database imports the snapshot to the same shape.
        await ResetDatabaseAsync();
        var result = await ImportAsync(exported);

        Assert.True(result.Applied);
        await using var db2 = CreateDb();
        var library = await db2.Libraries.SingleAsync();
        Assert.Equal("/data/tv", library.Path);
        Assert.Equal(MediaType.Tv, library.MediaType);
        Assert.Equal(RuleProfile.CompatibilityH264, library.RuleProfile);
        Assert.Equal(1080, library.MaxHeight);
        Assert.Equal("aac", library.VideoAudioCodec);
        Assert.Equal(160, library.VideoAudioBitrateKbps);
        Assert.True(library.DownmixToStereo);
        Assert.Equal("eng, jpn", library.KeepAudioLanguages);
        Assert.Equal("eng", library.KeepSubtitleLanguages);
        Assert.True(library.ReencodeLossyAudio);
        Assert.True(library.VmafQualityGateEnabled);
        Assert.Equal(91, library.MinVmafHarmonicMean);
        Assert.Equal(78, library.MinVmafMin);
        Assert.Equal(48, library.MinVmafCatastrophicMin);
        Assert.True(library.ClipVmafEnabled);
        Assert.Equal(2, library.VmafFrameSubsample);
        Assert.Equal(0.75, library.DurationTolerancePercent);
        Assert.False(library.RequireAudioRetained);
        Assert.True(library.RequireSubtitlesRetained);
        Assert.False(library.RequireSizeReduction);
        Assert.Equal(10, library.MinimumSizeSavingPercent);
        Assert.Equal(65, library.MaximumSizeSavingPercent);
        Assert.True(library.AudioLoudnessGateEnabled);
        Assert.Equal(0.5, library.MaxLoudnessDriftLufs);
        Assert.True(library.AudioClippingGateEnabled);
        Assert.Equal(-1, library.MaxTruePeakDbtp);
        Assert.False(library.ImageQualityGateEnabled);
        Assert.Equal(0.99, library.MinimumImageSsim);
        Assert.False(library.ImageMetadataGateEnabled);
        Assert.Equal(VideoQualityStrategy.AdaptiveVmaf, library.VideoQualityStrategy);
        Assert.True(library.AutoEnqueueEnabled);
        Assert.Equal(new TimeOnly(1, 0), library.AutoEnqueueWindowStart);
        Assert.Equal(new TimeOnly(6, 30), library.AutoEnqueueWindowEnd);
        Assert.Equal(EncoderMode.NvidiaNvenc, (await new SettingsStore(db2).GetQueueSettingsAsync(CancellationToken.None)).EncoderMode);
        Assert.Equal("plex-secret", (await db2.ActivityWatchers.SingleAsync()).ApiToken);
        Assert.Equal("notify-secret", (await db2.NotificationTargets.SingleAsync()).Token);
        Assert.Equal("arr-secret", (await db2.ArrConnections.SingleAsync()).ApiKey);
    }

    private async Task ResetDatabaseAsync()
    {
        await using var db = CreateDb();
        db.Libraries.RemoveRange(db.Libraries);
        db.ActivityWatchers.RemoveRange(db.ActivityWatchers);
        db.NotificationTargets.RemoveRange(db.NotificationTargets);
        db.ArrConnections.RemoveRange(db.ArrConnections);
        db.AppSettings.RemoveRange(db.AppSettings);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Import_stores_replace_automatically_off_for_a_library_that_saves_in_another_folder()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        var both = snapshot with { Libraries = [snapshot.Libraries[0] with { MoveOnComplete = true, TargetFolder = "/data/optimised", AutoReplace = true }] };

        var result = await ImportAsync(both);

        Assert.True(result.Applied);
        await using var restored = CreateDb();
        var library = await restored.Libraries.SingleAsync();
        Assert.True(library.MoveOnComplete);
        Assert.Equal("/data/optimised", library.TargetFolder);
        Assert.False(library.AutoReplace);
    }

    [Fact]
    public async Task Import_refuses_a_save_folder_inside_a_library_and_writes_nothing()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            db.Libraries.Add(new Library { Name = "TV", Path = "/data/tv", MediaType = MediaType.Tv });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        var films = snapshot.Libraries.Single(library => library.Name == "Films");
        // Only Films is in the file: the TV library it points into is one this server already has.
        var inside = snapshot with { Libraries = [films with { Name = "Renamed", MoveOnComplete = true, TargetFolder = "/data/tv/optimised" }] };

        var result = await ImportAsync(inside);

        Assert.False(result.Applied);
        Assert.Contains("inside the TV library", Assert.Single(result.Errors));
        await using var unchanged = CreateDb();
        var saved = await unchanged.Libraries.SingleAsync(library => library.Path == "/data/films");
        Assert.Equal("Films", saved.Name);
        Assert.False(saved.MoveOnComplete);
    }

    [Fact]
    public async Task Import_refuses_a_save_folder_that_cannot_be_a_path()
    {
        await using (var db = CreateDb())
        {
            db.Libraries.Add(new Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            await db.SaveChangesAsync();
        }
        var snapshot = await ExportAsync();
        var broken = snapshot with { Libraries = [snapshot.Libraries[0] with { MoveOnComplete = true, TargetFolder = "/data/opti\0mised" }] };

        var result = await ImportAsync(broken);

        Assert.False(result.Applied);
        Assert.Contains("not a path this server can use", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task Every_kind_of_integration_survives_an_export_and_restore()
    {
        await using (var db = CreateDb())
        {
            db.ActivityWatchers.AddRange(Enum.GetValues<ActivityWatcherType>().Select(type => new ActivityWatcher
            {
                Name = $"{type}", Type = type, BaseUrl = $"http://[::1]:8096/{type}", ApiToken = $"{type}-token"
            }));
            db.NotificationTargets.AddRange(Enum.GetValues<NotificationType>().Select(type => new NotificationTarget
            {
                Name = $"{type}", Type = type,
                Url = type == NotificationType.Telegram ? "-1001234567890" : $"https://notify.example.com/{type}",
                Token = "123456:ABC_def-123"
            }));
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "Channel", Type = NotificationType.Telegram, Url = "@optimisarr_alerts", Token = "654321:ABC_def-123"
            });
            db.ArrConnections.AddRange(Enum.GetValues<ArrConnectionType>().Select(type => new ArrConnection
            {
                Name = $"{type}", Type = type, BaseUrl = $"https://manager.example.com/{type}", ApiKey = $"{type}-key"
            }));
            await db.SaveChangesAsync();
        }

        var exported = await ExportAsync();
        await ResetDatabaseAsync();
        var result = await ImportAsync(exported);

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        var restored = await ExportAsync();
        Assert.Equal(exported.ActivityWatchers, restored.ActivityWatchers);
        Assert.Equal(exported.NotificationTargets, restored.NotificationTargets);
        Assert.Equal(exported.ArrConnections, restored.ArrConnections);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_backup_without_its_secrets_restores_and_keeps_the_stored_ones(string? removed)
    {
        await using (var db = CreateDb())
        {
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-token"
            });
            db.NotificationTargets.AddRange(
                new NotificationTarget { Name = "Chat", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123" },
                new NotificationTarget { Name = "Ntfy", Type = NotificationType.Ntfy, Url = "https://ntfy.example.com/x", Token = "ntfy-token" });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "sonarr-key"
            });
            await db.SaveChangesAsync();
        }

        var exported = await ExportAsync();
        var result = await ImportAsync(exported with
        {
            ActivityWatchers = exported.ActivityWatchers.Select(watcher => watcher with { ApiToken = removed }).ToList(),
            NotificationTargets = exported.NotificationTargets.Select(target => target with { Token = removed })
                .Append(new NotificationTargetSnapshot("New chat", "Telegram", "@optimisarr_alerts", true, true, true, removed))
                .ToList(),
            ArrConnections = exported.ArrConnections.Select(connection => connection with { ApiKey = removed }).ToList()
        });

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        await using var restored = CreateDb();
        Assert.Equal("plex-token", (await restored.ActivityWatchers.SingleAsync()).ApiToken);
        Assert.Equal("sonarr-key", (await restored.ArrConnections.SingleAsync()).ApiKey);
        Assert.Equal("123456:ABC_def-123", (await restored.NotificationTargets.SingleAsync(target => target.Name == "Chat")).Token);
        Assert.Equal("ntfy-token", (await restored.NotificationTargets.SingleAsync(target => target.Name == "Ntfy")).Token);
        Assert.Null((await restored.NotificationTargets.SingleAsync(target => target.Name == "New chat")).Token);
    }

    [Fact]
    public async Task A_different_service_under_a_saved_name_is_added_beside_it_and_nothing_saved_is_lost()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "Alerts", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123"
            });
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Media", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-token"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Home", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "sonarr-key"
            });
            await db.SaveChangesAsync();
        }

        var before = await ExportAsync();
        var file = EmptySnapshot() with
        {
            NotificationTargets = [new NotificationTargetSnapshot("Alerts", "Webhook", "https://hooks.example.com/x", true, true, true)],
            ActivityWatchers = [new ActivityWatcherSnapshot("Media", "Jellyfin", "http://jellyfin:8096", true, true)],
            ArrConnections =
            [
                new ArrConnectionSnapshot("Home", "Radarr", "http://radarr:7878", true, "radarr-key", false),
                new ArrConnectionSnapshot("Brand new", "Sonarr", "http://other:8989", true, null, false)
            ]
        };
        var result = await ImportAsync(file);

        Assert.True(result.Applied);
        Assert.Equal(["Media (Jellyfin)", "Alerts (Webhook)", "Home (Radarr)"], result.AddedBesideSameName);
        Assert.Empty(result.SecretsCleared);
        var after = await ExportAsync();
        Assert.Equal([before.NotificationTargets[0], file.NotificationTargets[0]], after.NotificationTargets.OrderBy(target => target.Type));
        Assert.Equal([file.ActivityWatchers[0] with { ShowViewerNames = true }, before.ActivityWatchers[0]], after.ActivityWatchers.OrderBy(watcher => watcher.Type));
        Assert.Equal([file.ArrConnections[1], file.ArrConnections[0], before.ArrConnections[0]], after.ArrConnections.OrderBy(connection => connection.Name).ThenBy(connection => connection.Type));

        var again = await ImportAsync(file);
        Assert.Empty(again.AddedBesideSameName);
        Assert.Equal((0, 1, 0, 1, 0, 2), (again.TargetsCreated, again.TargetsUpdated, again.WatchersCreated, again.WatchersUpdated, again.ArrConnectionsCreated, again.ArrConnectionsUpdated));
    }

    [Fact]
    public async Task A_stored_secret_is_never_sent_to_an_address_that_only_the_backup_knows()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.AddRange(
                new NotificationTarget { Name = "Hook", Type = NotificationType.Webhook, Url = "https://hooks.example.com/mine", Token = "hook-token" },
                new NotificationTarget { Name = "Open", Type = NotificationType.Ntfy, Url = "https://ntfy.example.com/mine" },
                new NotificationTarget { Name = "Chat", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123" });
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-token"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "sonarr-key"
            });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            NotificationTargets =
            [
                new NotificationTargetSnapshot("Hook", "Webhook", "https://elsewhere.example.net/theirs", true, true, true),
                new NotificationTargetSnapshot("Open", "Ntfy", "https://elsewhere.example.net/open", true, true, true),
                new NotificationTargetSnapshot("Chat", "Telegram", "@another_chat", true, true, true, " ")
            ],
            ActivityWatchers = [new ActivityWatcherSnapshot("Plex", "Plex", "http://elsewhere:32400", true, true, "")],
            ArrConnections = [new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://elsewhere:8989", true)]
        });

        Assert.True(result.Applied);
        Assert.Equal(["Plex (Plex)", "Hook (Webhook)", "Sonarr (Sonarr)"], result.SecretsCleared);
        Assert.Empty(result.AddedBesideSameName);
        await using var restored = CreateDb();
        var watcher = await restored.ActivityWatchers.SingleAsync();
        Assert.Equal(("http://elsewhere:32400", null), (watcher.BaseUrl, watcher.ApiToken));
        var manager = await restored.ArrConnections.SingleAsync();
        Assert.Equal(("http://elsewhere:8989", null), (manager.BaseUrl, manager.ApiKey));
        Assert.Null((await restored.NotificationTargets.SingleAsync(target => target.Name == "Hook")).Token);
        // A bot token only ever goes to Telegram, whichever chat it posts in.
        var chat = await restored.NotificationTargets.SingleAsync(target => target.Name == "Chat");
        Assert.Equal(("@another_chat", "123456:ABC_def-123"), (chat.Url, chat.Token));
    }

    [Fact]
    public async Task A_new_address_with_its_own_secret_in_the_file_is_restored_whole()
    {
        await using (var db = CreateDb())
        {
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "old-key"
            });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            ArrConnections = [new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://moved:8989", true, "new-key")]
        });

        Assert.Empty(result.SecretsCleared);
        await using var restored = CreateDb();
        var connection = await restored.ArrConnections.SingleAsync();
        Assert.Equal(("http://moved:8989", "new-key"), (connection.BaseUrl, connection.ApiKey));
    }

    [Fact]
    public async Task Two_targets_with_the_same_name_each_keep_their_own_provider()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.AddRange(
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123" },
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Webhook, Url = "https://hooks.example.com/x", Token = "hook-token" });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            NotificationTargets =
            [
                new NotificationTargetSnapshot("Alerts", "Webhook", "https://hooks.example.com/y", true, true, true),
                new NotificationTargetSnapshot("Alerts", "Telegram", "@optimisarr_alerts", true, true, true)
            ]
        });

        Assert.True(result.Applied);
        await using var restored = CreateDb();
        var telegram = await restored.NotificationTargets.SingleAsync(target => target.Type == NotificationType.Telegram);
        Assert.Equal(("@optimisarr_alerts", "123456:ABC_def-123"), (telegram.Url, telegram.Token));
        var webhook = await restored.NotificationTargets.SingleAsync(target => target.Type == NotificationType.Webhook);
        Assert.Equal(("https://hooks.example.com/y", null), (webhook.Url, webhook.Token));
        Assert.Equal(["Alerts (Webhook)"], result.SecretsCleared);
        Assert.Empty(result.AddedBesideSameName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restoring_a_backup_never_mixes_up_integrations_that_share_a_name(bool withSecrets)
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.AddRange(
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Webhook, Url = "https://hooks.example.com/a", Token = "tok-a" },
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Webhook, Url = "https://hooks.example.com/b", Token = "tok-b" });
            db.ActivityWatchers.AddRange(
                new ActivityWatcher { Name = "Media", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-token" },
                new ActivityWatcher { Name = "Media", Type = ActivityWatcherType.Jellyfin, BaseUrl = "http://jellyfin:8096", ApiToken = "jellyfin-token" });
            db.ArrConnections.AddRange(
                new ArrConnection { Name = "Manager", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "sonarr-key" },
                new ArrConnection { Name = "Manager", Type = ArrConnectionType.Radarr, BaseUrl = "http://radarr:7878", ApiKey = "radarr-key" });
            await db.SaveChangesAsync();
        }

        var before = await ExportAsync();
        var backup = withSecrets
            ? before
            : before with
            {
                NotificationTargets = before.NotificationTargets.Select(target => target with { Token = "" }).ToList(),
                ActivityWatchers = before.ActivityWatchers.Select(watcher => watcher with { ApiToken = "" }).ToList(),
                ArrConnections = before.ArrConnections.Select(connection => connection with { ApiKey = "" }).ToList()
            };

        var result = await ImportAsync(backup);

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        Assert.Equal((0, 2), (result.TargetsCreated, result.TargetsUpdated));
        Assert.Equal((0, 2), (result.WatchersCreated, result.WatchersUpdated));
        Assert.Equal((0, 2), (result.ArrConnectionsCreated, result.ArrConnectionsUpdated));
        var after = await ExportAsync();
        Assert.Equal(before.NotificationTargets, after.NotificationTargets);
        Assert.Equal(before.ActivityWatchers, after.ActivityWatchers);
        Assert.Equal(before.ArrConnections, after.ArrConnections);
    }

    [Fact]
    public async Task An_import_adds_a_second_target_with_a_name_already_in_use_and_keeps_the_first()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "Alerts", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123"
            });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            NotificationTargets =
            [
                new NotificationTargetSnapshot("Alerts", "Webhook", "https://hooks.example.com/x", true, true, true),
                new NotificationTargetSnapshot("Alerts", "Telegram", "@optimisarr_alerts", true, true, true)
            ]
        });

        Assert.True(result.Applied);
        await using var restored = CreateDb();
        Assert.Equal(
            [("-", "https://hooks.example.com/x"), ("123456:ABC_def-123", "@optimisarr_alerts")],
            (await restored.NotificationTargets.ToListAsync()).Select(target => (target.Token ?? "-", target.Url)).Order());
    }

    [Fact]
    public async Task An_import_that_cannot_tell_which_target_moved_leaves_the_saved_ones_and_their_tokens_alone()
    {
        await using (var db = CreateDb())
        {
            db.NotificationTargets.AddRange(
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Webhook, Url = "https://hooks.example.com/a", Token = "tok-a" },
                new NotificationTarget { Name = "Alerts", Type = NotificationType.Webhook, Url = "https://hooks.example.com/b", Token = "tok-b" });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            NotificationTargets = [new NotificationTargetSnapshot("Alerts", "Webhook", "https://hooks.example.com/c", true, true, true)]
        });

        Assert.True(result.Applied);
        await using var restored = CreateDb();
        Assert.Equal(
            [("https://hooks.example.com/a", "tok-a"), ("https://hooks.example.com/b", "tok-b"), ("https://hooks.example.com/c", null)],
            (await restored.NotificationTargets.OrderBy(target => target.Url).ToListAsync()).Select(target => (target.Url, target.Token)));
    }

    [Theory]
    [InlineData(NotificationType.Ntfy, "ntfy-token", "Webhook", true)]
    // Discord never uses a token, and a blank one was never a token.
    [InlineData(NotificationType.Webhook, "hook-token", "Discord", false)]
    [InlineData(NotificationType.Ntfy, "", "Webhook", false)]
    public async Task A_target_that_changes_provider_loses_its_token_and_says_so_only_if_one_is_needed(
        NotificationType saved, string token, string imported, bool said)
    {
        const string address = "https://alerts.example.com/api/webhooks/1";
        await using (var db = CreateDb())
        {
            db.NotificationTargets.Add(new NotificationTarget { Name = "Alerts", Type = saved, Url = address, Token = token });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            NotificationTargets = [new NotificationTargetSnapshot("Alerts", imported, address, true, true, true)]
        });

        await using var restored = CreateDb();
        var target = await restored.NotificationTargets.SingleAsync();
        Assert.Equal((imported, null), (target.Type.ToString(), target.Token));
        Assert.Equal(said ? ["Alerts (Webhook)"] : [], result.SecretsCleared);
    }

    [Fact]
    public async Task Changing_a_provider_at_the_same_address_drops_its_secret_and_names_the_entry()
    {
        await using (var db = CreateDb())
        {
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Media", Type = ActivityWatcherType.Plex, BaseUrl = "http://media:8096", ApiToken = "media-token"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Manager", Type = ArrConnectionType.Sonarr, BaseUrl = "http://manager:7878/", ApiKey = "manager-key"
            });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            ActivityWatchers = [new ActivityWatcherSnapshot("Media", "Jellyfin", "http://media:8096", true, true)],
            ArrConnections = [new ArrConnectionSnapshot("Manager", "Radarr", "http://manager:7878", true)]
        });

        Assert.True(result.Applied);
        Assert.Equal(["Media (Jellyfin)", "Manager (Radarr)"], result.SecretsCleared);
        await using var restored = CreateDb();
        var watcher = await restored.ActivityWatchers.SingleAsync();
        Assert.Equal((ActivityWatcherType.Jellyfin, (string?)null), (watcher.Type, watcher.ApiToken));
        var manager = await restored.ArrConnections.SingleAsync();
        Assert.Equal((ArrConnectionType.Radarr, (string?)null), (manager.Type, manager.ApiKey));
    }

    [Fact]
    public async Task Changing_a_provider_at_the_same_address_with_a_new_secret_restores_the_new_secret()
    {
        await using (var db = CreateDb())
        {
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Media", Type = ActivityWatcherType.Plex, BaseUrl = "http://media:8096", ApiToken = "old-token"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Manager", Type = ArrConnectionType.Sonarr, BaseUrl = "http://manager:7878/", ApiKey = "old-key"
            });
            await db.SaveChangesAsync();
        }

        var result = await ImportAsync(EmptySnapshot() with
        {
            ActivityWatchers = [new ActivityWatcherSnapshot("Media", "Jellyfin", "http://media:8096", true, true, "new-token")],
            ArrConnections = [new ArrConnectionSnapshot("Manager", "Radarr", "http://manager:7878", true, "new-key")]
        });

        Assert.True(result.Applied);
        Assert.Empty(result.SecretsCleared);
        await using var restored = CreateDb();
        var watcher = await restored.ActivityWatchers.SingleAsync();
        Assert.Equal((ActivityWatcherType.Jellyfin, "new-token"), (watcher.Type, watcher.ApiToken));
        var manager = await restored.ArrConnections.SingleAsync();
        Assert.Equal((ArrConnectionType.Radarr, "new-key"), (manager.Type, manager.ApiKey));
    }

    /// <summary>
    /// The file the first release to export Sonarr/Radarr wrote: no secrets, and none of the fields
    /// added since. The settings are ones this version no longer accepts from its own Settings page.
    /// </summary>
    [Fact]
    public async Task A_backup_from_the_first_version_that_had_one_still_restores()
    {
        const string json = """
            {
              "version": 1,
              "exportedAt": "2026-06-10T08:00:00+00:00",
              "settings": { "queue.maxConcurrentJobs": "0", "queue.encoderMode": "Retired" },
              "libraries": [{
                "name": "Films", "path": "/data/films", "mediaType": "Film", "ruleProfile": "ConservativeHevc",
                "enabled": true, "priority": 0, "minFileSizeBytes": null, "maxHeight": null, "targetVideoCodec": null,
                "targetContainer": null, "hdrHandling": null, "excludePaths": null, "qualityCrf": null,
                "encoderPreset": null, "moveOnComplete": false, "targetFolder": null
              }],
              "activityWatchers": [
                { "name": "Plex", "type": "Plex", "baseUrl": "http://plex:32400", "enabled": true, "refreshOnReplace": true }
              ],
              "notificationTargets": [{
                "name": "Ntfy", "type": "Ntfy", "url": "http://ntfy/my topic", "enabled": true,
                "notifyOnReplacement": true, "notifyOnFailure": true
              }],
              "arrConnections": [{ "name": "Sonarr", "type": "Sonarr", "baseUrl": "http://sonarr:8989/", "enabled": true }]
            }
            """;

        var result = await ImportAsync(ReadAsTheApiDoes(json));

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        Assert.Equal(
            (1, 1, 1, 1),
            (result.LibrariesCreated, result.WatchersCreated, result.TargetsCreated, result.ArrConnectionsCreated));
        await using var db = CreateDb();
        var settings = await new SettingsStore(db).GetQueueSettingsAsync(CancellationToken.None);
        Assert.Equal(SettingsStore.DefaultMaxConcurrentJobs, settings.MaxConcurrentJobs);
        Assert.Equal(EncoderMode.Auto, settings.EncoderMode);
    }

    [Fact]
    public async Task A_backup_cut_down_to_one_section_imports_that_section()
    {
        var result = await ImportAsync(ReadAsTheApiDoes("""
            { "version": 1, "activityWatchers": [
              { "name": "Plex", "type": "Plex", "baseUrl": "http://plex:32400", "enabled": true, "refreshOnReplace": true } ] }
            """));

        Assert.True(result.Applied, string.Join("; ", result.Errors));
        Assert.Equal(1, result.WatchersCreated);
    }

    [Theory]
    [InlineData("setting")]
    [InlineData("library")]
    [InlineData("watcher")]
    [InlineData("target")]
    [InlineData("connection")]
    public async Task One_bad_entry_anywhere_leaves_everything_as_it_was(string bad)
    {
        await using (var db = CreateDb())
        {
            await new SettingsStore(db).SetMaxConcurrentJobsAsync(3, CancellationToken.None);
            db.Libraries.Add(new Optimisarr.Data.Library { Name = "Films", Path = "/data/films", MediaType = MediaType.Film });
            db.ActivityWatchers.Add(new ActivityWatcher
            {
                Name = "Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex:32400", ApiToken = "plex-token"
            });
            db.NotificationTargets.Add(new NotificationTarget
            {
                Name = "Chat", Type = NotificationType.Telegram, Url = "-1001234567890", Token = "123456:ABC_def-123"
            });
            db.ArrConnections.Add(new ArrConnection
            {
                Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr:8989", ApiKey = "sonarr-key"
            });
            await db.SaveChangesAsync();
        }

        var before = await ExportAsync();
        var films = Assert.Single(before.Libraries);
        var settings = new Dictionary<string, string> { [SettingKeys.MaxConcurrentJobs] = "8" };
        if (bad == "setting")
        {
            settings["no.such.setting"] = "1";
        }

        // Each section first changes a stored entry and adds a good one, so a partial import would show.
        var result = await ImportAsync(before with
        {
            Settings = settings,
            Libraries =
            [
                films with { Name = "Renamed" },
                films with { Path = "/data/new", MediaType = bad == "library" ? "999" : "Film" }
            ],
            ActivityWatchers =
            [
                new ActivityWatcherSnapshot("Plex", "Plex", "http://moved:32400", true, true, "new-token"),
                new ActivityWatcherSnapshot("Emby", "Emby", bad == "watcher" ? "emby:8096" : "http://emby:8096", true, true)
            ],
            NotificationTargets =
            [
                new NotificationTargetSnapshot("Chat", "Telegram", "@optimisarr_alerts", true, true, true, "654321:ABC"),
                new NotificationTargetSnapshot("Hook", "Webhook", bad == "target" ? "-1001234567890" : "https://hooks/x", true, true, true)
            ],
            ArrConnections =
            [
                new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://moved:8989", true, "new-key"),
                new ArrConnectionSnapshot("Radarr", "Radarr", bad == "connection" ? "radarr" : "http://radarr:7878", true)
            ]
        });

        Assert.False(result.Applied);
        Assert.Single(result.Errors);
        var after = await ExportAsync();
        Assert.Equal(before.Settings, after.Settings);
        Assert.Equal(before.Libraries, after.Libraries);
        Assert.Equal(before.ActivityWatchers, after.ActivityWatchers);
        Assert.Equal(before.NotificationTargets, after.NotificationTargets);
        Assert.Equal(before.ArrConnections, after.ArrConnections);
    }

    private static ConfigSnapshot ReadAsTheApiDoes(string json) =>
        JsonSerializer.Deserialize<ConfigSnapshot>(json, JsonSerializerOptions.Web)!;

    private async Task<ConfigSnapshot> ExportAsync()
    {
        await using var db = CreateDb();
        return await new ConfigPortabilityService(db, new SettingsStore(db), _clock).ExportAsync(CancellationToken.None);
    }

    private async Task<ConfigImportResult> ImportAsync(ConfigSnapshot snapshot)
    {
        await using var db = CreateDb();
        return await new ConfigPortabilityService(db, new SettingsStore(db), _clock).ImportAsync(snapshot, CancellationToken.None);
    }

    private static ConfigSnapshot EmptySnapshot() => new(
        ConfigSnapshot.CurrentVersion,
        DateTimeOffset.UnixEpoch,
        new Dictionary<string, string>(),
        [],
        [],
        [],
        []);

    private OptimisarrDbContext CreateDb() => new(_options);

    public void Dispose() => _connection.Dispose();
}
