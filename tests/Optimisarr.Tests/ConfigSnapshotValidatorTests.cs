using Optimisarr.Core.Settings;

namespace Optimisarr.Tests;

public sealed class ConfigSnapshotValidatorTests
{
    [Fact]
    public void An_empty_entry_is_reported_by_its_position()
    {
        var result = ConfigSnapshotValidator.Validate(
            Empty() with
            {
                Settings = new Dictionary<string, string> { ["queue.maxConcurrentJobs"] = null! },
                Libraries = [null!],
                ActivityWatchers = [null!],
                NotificationTargets = [null!],
                ArrConnections = [null!]
            },
            AllowedKeys);

        Assert.Equal(
            [
                "Setting queue.maxConcurrentJobs has no value.",
                "Library #1 is empty.",
                "Activity watcher #1 is empty.",
                "Notification target #1 is empty.",
                "Sonarr/Radarr connection #1 is empty."
            ],
            result.Errors);
    }

    [Theory]
    [InlineData("Bogus")]
    [InlineData("999")]
    [InlineData("")]
    public void An_unknown_work_placement_is_refused(string placement)
    {
        var films = Films() with { WorkPlacement = placement };

        var result = ConfigSnapshotValidator.Validate(Empty() with { Libraries = [films] }, AllowedKeys);

        Assert.Equal([$"Library #1 work placement is not valid: {placement}."], result.Errors);
        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [films with { WorkPlacement = null }] }, AllowedKeys).IsValid);
    }

    [Fact]
    public void Two_libraries_with_the_same_folder_are_refused()
    {
        var result = ConfigSnapshotValidator.Validate(
            Empty() with { Libraries = [Films(), Films() with { Path = "/data/tv" }, Films() with { Path = " /data/films " }] },
            AllowedKeys);

        Assert.Equal(["Library #3 has the same path as library #1."], result.Errors);
    }

    private static LibrarySnapshot Films() => new("Films", "/data/films", "Film", "ConservativeHevc", true, 0,
        null, null, null, null, null, null, null, null, false, null);

    [PosixFact]
    public void A_half_filled_manager_path_mapping_is_refused()
    {
        var sonarr = new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://sonarr:8989", true);

        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { ArrConnections = [sonarr with { RemotePathPrefix = "/tv", LocalPathPrefix = "/data/tv" }] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { ArrConnections = [sonarr with { RemotePathPrefix = "/tv" }] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { ArrConnections = [sonarr with { LocalPathPrefix = "/data/tv" }] }, AllowedKeys).IsValid);
    }

    [Theory]
    [InlineData("tv", "/data/tv")]
    [InlineData("/tv", "data/tv")]
    [InlineData("/tv/../etc", "/data/tv")]
    [InlineData("/tv", "/data/../etc")]
    public void An_imported_path_mapping_is_held_to_the_same_rules_as_a_saved_one(string remote, string local)
    {
        var sonarr = new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://sonarr:8989", true, RemotePathPrefix: remote, LocalPathPrefix: local);

        var result = ConfigSnapshotValidator.Validate(Empty() with { ArrConnections = [sonarr] }, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("path mapping"));
    }

    [PosixFact]
    public void An_imported_path_mapping_written_for_a_windows_manager_is_accepted()
    {
        var sonarr = new ArrConnectionSnapshot("Sonarr", "Sonarr", "http://sonarr:8989", true, RemotePathPrefix: @"D:\TV", LocalPathPrefix: "/data/tv");

        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { ArrConnections = [sonarr] }, AllowedKeys).IsValid);
    }

    [Fact]
    public void An_imported_silence_trim_is_held_to_the_same_rules_as_a_saved_one()
    {
        var music = new LibrarySnapshot("Music", "/music", "Music", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
        { TrimAudioSilence = true, AudioSilenceThresholdDb = -60, AudioSilenceMinimumSeconds = 2 };

        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [music] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [music with { AudioSilenceThresholdDb = 0 }] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [music with { AudioQualityReportingEnabled = true }] }, AllowedKeys).IsValid);
    }

    [Fact]
    public void Quality_first_configuration_requires_explicit_targets_and_preserves_its_opt_ins_in_json()
    {
        var audio = new LibrarySnapshot("Music", "/music", "Music", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null) { AdaptiveAudioQuality = true };
        var image = audio with { Path = "/photos", MediaType = "Photo", AdaptiveAudioQuality = false, AdaptiveImageQuality = true };
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [audio, image] }, AllowedKeys).IsValid);
        audio = audio with { AudioQualityGateEnabled = true, MaximumAudioQualityDistance = 0.02 };
        image = image with { ImagePerceptualGateEnabled = true, MinimumImagePerceptualScore = 85 };
        var snapshot = Empty() with { Libraries = [audio, image] };
        Assert.True(ConfigSnapshotValidator.Validate(snapshot, AllowedKeys).IsValid);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ConfigSnapshot>(System.Text.Json.JsonSerializer.Serialize(snapshot))!;
        Assert.True(restored.Libraries[0].AdaptiveAudioQuality);
        Assert.True(restored.Libraries[1].AdaptiveImageQuality);
    }

    [Fact]
    public void Soundtrack_quality_first_requires_its_gate_and_re_encoded_audio_and_survives_json()
    {
        var film = new LibrarySnapshot("Films", "/films", "Film", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null) { AdaptiveSoundtrackQuality = true, VideoAudioCodec = "aac" };
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [film] }, AllowedKeys).IsValid);
        film = film with { SoundtrackQualityGateEnabled = true, MaximumSoundtrackQualityDistance = 0.001 };
        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [film] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [film with { VideoAudioCodec = "copy" }] }, AllowedKeys).IsValid);
        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { Libraries = [film with { WorkPlacement = "WorkerOnly" }] }, AllowedKeys).IsValid);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ConfigSnapshot>(
            System.Text.Json.JsonSerializer.Serialize(Empty() with { Libraries = [film] }))!;
        Assert.True(restored.Libraries[0].AdaptiveSoundtrackQuality);
    }

    private static readonly IReadOnlySet<string> AllowedKeys =
        new HashSet<string> { "queue.maxConcurrentJobs", "queue.encoderMode" };

    [Fact]
    public void A_minimal_snapshot_is_valid()
    {
        var result = ConfigSnapshotValidator.Validate(Empty(), AllowedKeys);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1.0)]
    [InlineData(2.0)]
    [InlineData(double.NaN)]
    public void An_enabled_audio_gate_cannot_be_imported_without_a_valid_limit(double? limit)
    {
        var library = new LibrarySnapshot("Music", "/data/music", "Music", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
            { AudioQualityGateEnabled = true, MaximumAudioQualityDistance = limit };
        var result = ConfigSnapshotValidator.Validate(Empty() with { Libraries = [library] }, AllowedKeys);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("audio quality gate"));
    }

    [Fact]
    public void Perceptual_image_gates_require_version_four_an_explicit_finite_limit_and_image_library()
    {
        var library = new LibrarySnapshot("Photos", "/data/photos", "Photo", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
            { ImagePerceptualGateEnabled = true, MinimumImagePerceptualScore = 80 };
        var snapshot = Empty() with { Libraries = [library] };
        Assert.True(ConfigSnapshotValidator.Validate(snapshot, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(snapshot with { Version = 3 }, AllowedKeys).IsValid);
        foreach (double? limit in new double?[] { null, -1, 101, double.NaN, double.PositiveInfinity })
            Assert.False(ConfigSnapshotValidator.Validate(snapshot with { Libraries = [library with { MinimumImagePerceptualScore = limit }] }, AllowedKeys).IsValid);
        Assert.False(ConfigSnapshotValidator.Validate(snapshot with { Libraries = [library with { MediaType = "Music" }] }, AllowedKeys).IsValid);
        Assert.True(ConfigSnapshotValidator.Validate(snapshot with { Libraries = [library with {
            ImagePerceptualGateEnabled = false, ImagePerceptualReportingEnabled = true, MinimumImagePerceptualScore = null }] }, AllowedKeys).IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(double.NaN)]
    public void A_backup_cannot_import_an_invalid_minimum_saving_policy(double percent)
    {
        var library = new LibrarySnapshot(
            "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
        { MinimumSizeSavingPercent = percent };
        var result = ConfigSnapshotValidator.Validate(
            Empty() with { Libraries = [library] }, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("minimum useful saving", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_backup_cannot_import_conflicting_saving_targets()
    {
        var library = new LibrarySnapshot(
            "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
        { MinimumSizeSavingPercent = 70, MaximumSizeSavingPercent = 65 };
        var result = ConfigSnapshotValidator.Validate(
            Empty() with { Libraries = [library] }, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("cannot exceed", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(double.NaN)]
    public void A_backup_cannot_import_an_invalid_maximum_saving_policy(double percent)
    {
        var library = new LibrarySnapshot(
            "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
        { MaximumSizeSavingPercent = percent };
        var result = ConfigSnapshotValidator.Validate(
            Empty() with { Libraries = [library] }, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("maximum allowed saving", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Enforced_audio_gates_require_a_backup_version_that_older_software_rejects()
    {
        Assert.True(ConfigSnapshot.CurrentVersion >= 2);
        var library = new LibrarySnapshot("Music", "/data/music", "Music", "ConservativeHevc", true, 0,
            null, null, null, null, null, null, null, null, false, null)
            { AudioQualityGateEnabled = true, MaximumAudioQualityDistance = 0.01 };
        Assert.False(ConfigSnapshotValidator.Validate(Empty() with { Version = 1, Libraries = [library] }, AllowedKeys).IsValid);
        Assert.True(ConfigSnapshotValidator.Validate(Empty() with { Version = 1 }, AllowedKeys).IsValid);
    }

    [Fact]
    public void A_newer_version_is_rejected()
    {
        var snapshot = Empty() with { Version = ConfigSnapshot.CurrentVersion + 1 };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("newer Optimisarr"));
    }

    [Fact]
    public void An_unknown_setting_key_is_rejected()
    {
        var snapshot = Empty() with
        {
            Settings = new Dictionary<string, string> { ["queue.maxConcurrentJobs"] = "2", ["evil.key"] = "x" }
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("evil.key"));
    }

    [Fact]
    public void A_library_with_a_bad_enum_or_blank_field_is_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    Name: "",
                    Path: "/data/tv",
                    MediaType: "NotAType",
                    RuleProfile: "ConservativeHevc",
                    Enabled: true,
                    Priority: 0,
                    MinFileSizeBytes: null,
                    MaxHeight: null,
                    TargetVideoCodec: null,
                    TargetContainer: null,
                    HdrHandling: "Nonsense",
                    ExcludePaths: null,
                    QualityCrf: null,
                    EncoderPreset: null,
                    MoveOnComplete: false,
                    TargetFolder: null)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("name is required"));
        Assert.Contains(result.Errors, e => e.Contains("media type is not valid"));
        Assert.Contains(result.Errors, e => e.Contains("HDR handling is not valid"));
    }

    [Fact]
    public void Undefined_numeric_enum_values_are_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "999", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("media type is not valid"));
    }

    [Fact]
    public void A_well_formed_library_watcher_and_target_are_valid()
    {
        var snapshot = Empty() with
        {
            Settings = new Dictionary<string, string> { ["queue.maxConcurrentJobs"] = "3" },
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 5,
                    null, 1080, "hevc", "mkv", "Exclude", null, 22, "slow", false, null)
            ],
            ActivityWatchers =
            [
                new ActivityWatcherSnapshot("Living room Plex", "Plex", "http://10.0.0.2:32400", true, true)
            ],
            NotificationTargets =
            [
                new NotificationTargetSnapshot("ntfy", "Ntfy", "https://ntfy.sh/optimisarr", true, true, true)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Fact]
    public void A_library_with_malformed_kept_audio_languages_is_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    KeepAudioLanguages: "english")
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("kept audio languages"));
    }

    [Fact]
    public void A_library_with_a_valid_vmaf_override_is_accepted()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    VmafQualityGateEnabled: true,
                    MinVmafHarmonicMean: 93,
                    MinVmafMin: 80,
                    MinVmafCatastrophicMin: 50,
                    ClipVmafEnabled: true,
                    VmafFrameSubsample: 2)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Fact]
    public void A_library_with_an_unknown_video_quality_strategy_is_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    VideoQualityStrategy: "Guess")
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("video quality strategy"));
    }

    [Fact]
    public void Adaptive_video_quality_requires_a_vmaf_target_in_backups()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    VideoQualityStrategy: "AdaptiveVmaf")
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("enabled per-library VMAF target"));
    }

    [Fact]
    public void A_library_with_invalid_vmaf_floors_or_sampling_is_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, null, false, null,
                    MinVmafHarmonicMean: 70,
                    MinVmafMin: 80,
                    MinVmafCatastrophicMin: 90,
                    VmafFrameSubsample: 11)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("sampling interval"));
        Assert.Contains(result.Errors, error => error.Contains("catastrophic floor cannot exceed"));
        Assert.Contains(result.Errors, error => error.Contains("fifth-percentile floor cannot exceed"));
    }

    [Fact]
    public void A_library_with_an_unknown_encoder_effort_is_rejected()
    {
        var snapshot = Empty() with
        {
            Libraries =
            [
                new LibrarySnapshot(
                    "Films", "/data/films", "Film", "ConservativeHevc", true, 0,
                    null, null, null, null, null, null, null, "not-a-preset", false, null)
            ]
        };

        var result = ConfigSnapshotValidator.Validate(snapshot, AllowedKeys);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("encoder effort"));
    }

    private static ConfigSnapshot Empty() => new(
        ConfigSnapshot.CurrentVersion,
        DateTimeOffset.UnixEpoch,
        new Dictionary<string, string>(),
        [],
        [],
        [],
        []);
}
