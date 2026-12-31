using Optimisarr.Api.Queue;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class QueueDispatcherSafetyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Worker_only_interactive_work_never_falls_back_to_local_execution(bool workersEnabled)
    {
        var now = DateTimeOffset.UtcNow;
        var sample = new QueuedJob(1, 1, int.MaxValue, now, Placement: WorkPlacement.WorkerOnly, WorkerRequired: true);
        Assert.Empty(QueueDispatcher.SelectLocallyRunnable([sample], new Dictionary<int, DateTimeOffset>(), workersEnabled, _ => true, now));
    }

    [Fact]
    public void Predicted_size_failure_is_terminal_without_claiming_a_finished_output()
    {
        var now = DateTimeOffset.UtcNow;
        var job = new Job { Status = JobStatus.Probing, SourceSha256 = new string('a', 64) };
        SizePredictionFailure.Apply(job, 20, "Size saving prediction: samples project 125%. The full encode was not run.", now, rejectedOn: "libx265");
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(FailureCategory.SizeSaving, job.FailureCategory);
        Assert.Equal(now, job.FinishedAt);
        Assert.Equal(20, job.AdaptiveVideoQuality);
        Assert.Null(job.WorkOutputPath);
        Assert.Null(job.VerificationPassed);
        Assert.Null(job.OutputSizeBytes);
        Assert.Equal(new string('a', 64), job.SourceSha256);
    }

    [Fact]
    public void Software_decode_retry_keeps_source_identity_but_discards_the_previous_verdict()
    {
        var job = new Job
        {
            SourceSha256 = new string('a', 64), VerifiedSourceSha256 = new string('a', 64),
            VerifiedOutputSha256 = new string('b', 64), VerificationPassed = false,
            VerifiedAt = DateTimeOffset.UtcNow, OutputSizeBytes = 100
        };
        QueueDispatcher.ResetForSoftwareDecode(job, DateTimeOffset.UtcNow);
        Assert.Equal(new string('a', 64), job.SourceSha256);
        Assert.Null(job.VerifiedSourceSha256);
        Assert.Null(job.VerifiedOutputSha256);
        Assert.Null(job.VerificationPassed);
        Assert.Null(job.VerifiedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_verdict_keeps_the_identity_of_the_files_it_judged_whether_or_not_they_passed(bool passed)
    {
        var job = new Job();
        var outcome = new VerificationOutcome(new Optimisarr.Core.Verification.VerificationReport(
            [new("Perceptual quality (VMAF)", passed ? Optimisarr.Core.Verification.CheckOutcome.Passed : Optimisarr.Core.Verification.CheckOutcome.Failed, "94")]),
            OutputSizeBytes: 10);

        QueueDispatcher.RecordVerdict(job, outcome, "{}", new string('a', 64), new string('b', 64), DateTimeOffset.UtcNow);

        Assert.Equal(passed, job.VerificationPassed);
        Assert.Equal(new string('a', 64), job.VerifiedSourceSha256);
        Assert.Equal(new string('b', 64), job.VerifiedOutputSha256);
    }

    [Fact]
    public void A_new_attempt_forgets_an_earlier_acceptance()
    {
        var job = new Job { AcceptedBelowTargetAt = DateTimeOffset.UtcNow };

        QueueDispatcher.PrepareForAttempt(job, DateTimeOffset.UtcNow);

        Assert.Null(job.AcceptedBelowTargetAt);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, false)]
    [InlineData(0, 1, false)]
    public void Fresh_track_cleanup_plan_must_still_contain_a_removal(
        int audioRemovals,
        int subtitleRemovals,
        bool shouldCancel)
    {
        Assert.Equal(
            shouldCancel,
            QueueDispatcher.TrackCleanupHasNoRemovalWork(
                RuleProfile.TrackCleanup,
                audioRemovals,
                subtitleRemovals));
    }

    [Fact]
    public void A_fresh_probe_below_the_librarys_minimum_cancels_a_track_cleanup_job()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = ["eng"], MinimumTrackRemovalSavingPercent = 5,
        };
        var media = new MediaProperties("matroska,webm", "hevc", 3840, 2160, 60L * 1024 * 1024 * 1024, false, "Films/Film.mkv",
            AudioLanguages: ["eng", "fra"]) { AudioTrackBytes = [4_000_000_000, 6_000_000_000] };
        // The inventory said the French track was 6 GB; the file on disk now says 120 MB.
        var fresh = MediaProbeService.Parse("""
            {"streams":[
              {"codec_type":"video","codec_name":"hevc"},
              {"codec_type":"audio","codec_name":"truehd","tags":{"language":"eng","NUMBER_OF_BYTES":"4000000000"}},
              {"codec_type":"audio","codec_name":"ac3","tags":{"language":"fra","NUMBER_OF_BYTES":"125829120"}}
            ],"format":{"format_name":"matroska,webm"}}
            """, ".mkv");

        Assert.Equal(
            "Removing these tracks would save about 120 MB (0.19%), below this library's minimum of 5%",
            QueueDispatcher.TrackRemovalMinimumRefusal(media, rules, [1], [], fresh));
        Assert.Null(QueueDispatcher.TrackRemovalMinimumRefusal(media, rules, [1], [], freshProbe: null));
        Assert.Null(QueueDispatcher.TrackRemovalMinimumRefusal(
            media, rules with { MinimumTrackRemovalSavingPercent = null }, [1], [], fresh));
        Assert.Null(QueueDispatcher.TrackRemovalMinimumRefusal(
            media, RuleProfileDefaults.For(RuleProfile.ConservativeHevc) with { MinimumTrackRemovalSavingPercent = 5 }, [1], [], fresh));
    }

    // --- Restart recovery of a delivered remote candidate --------------------------------------

    [Fact]
    public void A_delivered_candidate_interrupted_mid_verification_is_kept_rather_than_discarded()
    {
        // The expensive part — the encode — happened on another machine and is finished. Only this
        // machine's verdict was interrupted, so the candidate waits for verification to run again.
        var delivered = RemoteCandidate.PathFor("/work/42", jobId: 7, extension: ".mkv");

        Assert.Equal(
            QueueDispatcher.RecoveryAction.KeepDelivered,
            QueueDispatcher.RecoveryActionFor(JobStatus.Verifying, delivered, attempt: 1));
    }

    [Fact]
    public void An_interrupted_local_verification_is_requeued_as_before()
    {
        // A local encode that was being verified has a half-trusted output and a source still
        // here; re-encoding is the honest recovery, exactly as it always was.
        Assert.Equal(
            QueueDispatcher.RecoveryAction.Requeue,
            QueueDispatcher.RecoveryActionFor(JobStatus.Verifying, "/work/42/Film.opt.mkv", attempt: 1));
    }

    [Fact]
    public void An_interrupted_local_job_out_of_attempts_is_failed()
    {
        Assert.Equal(
            QueueDispatcher.RecoveryAction.Fail,
            QueueDispatcher.RecoveryActionFor(JobStatus.Transcoding, "/work/42/Film.opt.mkv", attempt: 1_000));
    }

    [Fact]
    public void A_delivered_candidate_is_recognised_by_its_name_and_a_local_output_is_not()
    {
        Assert.True(RemoteCandidate.IsDelivered(RemoteCandidate.PathFor("/work/1", 3, ".mp4")));
        Assert.False(RemoteCandidate.IsDelivered("/work/1/Film.opt.mp4"));
        Assert.False(RemoteCandidate.IsDelivered(null));
    }

    [Fact]
    public void Other_profiles_are_not_cancelled_by_the_track_cleanup_guard()
    {
        Assert.False(QueueDispatcher.TrackCleanupHasNoRemovalWork(
            RuleProfile.RemuxCleanup,
            audioRemovalCount: 0,
            subtitleRemovalCount: 0));
    }

    [Fact]
    public void Calibration_uses_its_concrete_preset_quality_without_an_adaptive_search()
    {
        Assert.False(QueueDispatcher.ShouldSelectAdaptiveQuality(
            VideoQualityStrategy.AdaptiveVmaf,
            hasVideoCodec: true,
            hasVideoQuality: true,
            hasAdaptiveQuality: false,
            isCalibration: true));
    }

    [Fact]
    public void Normal_and_preview_jobs_keep_the_selected_adaptive_quality_path()
    {
        Assert.True(QueueDispatcher.ShouldSelectAdaptiveQuality(
            VideoQualityStrategy.AdaptiveVmaf,
            hasVideoCodec: true,
            hasVideoQuality: true,
            hasAdaptiveQuality: false,
            isCalibration: false));
    }

    [Theory]
    [InlineData(WorkPlacement.Anywhere)]
    [InlineData(WorkPlacement.PreferWorker)]
    [InlineData(WorkPlacement.WorkerOnly)]
    [InlineData(WorkPlacement.LocalOnly)]
    public void Only_work_a_worker_cannot_be_asked_to_do_overrides_the_operators_placement(WorkPlacement placement)
    {
        Assert.Equal(WorkPlacement.LocalOnly, QueueDispatcher.EffectivePlacement(placement, keepOnServer: true));
        Assert.Equal(placement, QueueDispatcher.EffectivePlacement(placement, keepOnServer: false));
    }

    [Theory]
    [InlineData(true, true, MediaKind.Video, true, true)]
    [InlineData(false, true, MediaKind.Video, true, false)]
    [InlineData(true, false, MediaKind.Video, true, false)]
    [InlineData(true, true, MediaKind.Audio, true, false)]
    // A preview or calibration sample shows a normal encode, so any worker may make it.
    [InlineData(true, true, MediaKind.Video, false, false)]
    public void Only_a_job_that_will_be_upscaled_needs_a_worker_with_a_proved_engine(
        bool featureOn, bool libraryOptedIn, MediaKind kind, bool replaceBound, bool needsEngine)
    {
        var server = SuperResolutionOptions.Defaults with { Enabled = featureOn };

        var saved = QueueDispatcher.SuperResolutionNeed(server, libraryOptedIn, null, null, null, kind, replaceBound);
        var chosen = QueueDispatcher.SuperResolutionNeed(
            server, libraryOptedIn, "realesrgan", "realesrgan-x4plus", 4, kind, replaceBound);

        Assert.Equal(needsEngine ? new("realcugan", RealCuganModelCatalog.PresetMixed, 2, 1) : null, saved);
        Assert.Equal(needsEngine ? new("realesrgan", "realesrgan-x4plus", 4, 0) : null, chosen);
    }

    [Theory]
    [InlineData(WorkPlacement.WorkerOnly, false, false)]
    [InlineData(WorkPlacement.WorkerOnly, true, false)]
    [InlineData(WorkPlacement.PreferWorker, false, true)]
    [InlineData(WorkPlacement.PreferWorker, true, false)]
    [InlineData(WorkPlacement.Anywhere, false, true)]
    [InlineData(WorkPlacement.Anywhere, true, true)]
    public void An_upscaling_job_waits_only_for_a_worker_that_proved_its_engine_run(
        WorkPlacement placement, bool proved, bool runsHere)
    {
        var now = DateTimeOffset.UtcNow;
        var need = new SuperResolutionRequirement("realcugan", "mixed", 2, 1);
        // An ordinary worker is online either way, and that alone must not hold an upscaling job.
        var availability = new WorkerAvailability(RemoteWorkersOn: true, AWorkerCouldTakeWork: true)
        {
            SuperResolution = [new([new("realcugan", [new("mixed", 2, proved ? [0, 1] : [0])], new(0, "Test GPU"))])],
        };
        var job = new QueuedJob(1, 1, 0, now, Placement: placement, Kind: MediaKind.Video, SuperResolution: need);

        var runnable = QueueDispatcher.SelectLocallyRunnable(
            [job], new Dictionary<int, DateTimeOffset> { [1] = now }, availability.RemoteWorkersOn,
            queued => availability.CouldTake(queued.SuperResolution), now);

        Assert.Equal(runsHere, runnable.Count == 1);
    }

    [Theory]
    [InlineData("hevc_nvenc")]
    [InlineData("h264_qsv")]
    [InlineData("hevc_vaapi")]
    [InlineData("libx265")]
    public void Remote_worker_deliveries_never_apply_worker_gpu_acceleration_to_server_verification(string workerEncoder)
    {
        Assert.Equal(
            Optimisarr.Core.Verification.VmafAcceleration.None,
            QueueDispatcher.SelectServerVerificationAcceleration(
                workerEncoder,
                usedHardwareDecode: true,
                encodedRemotely: true));
    }

    [Theory]
    [InlineData("hevc_nvenc", true, Optimisarr.Core.Verification.VmafAcceleration.Cuda)]
    [InlineData("h264_qsv", true, Optimisarr.Core.Verification.VmafAcceleration.Qsv)]
    [InlineData("hevc_vaapi", true, Optimisarr.Core.Verification.VmafAcceleration.Vaapi)]
    [InlineData("hevc_nvenc", false, Optimisarr.Core.Verification.VmafAcceleration.None)]
    [InlineData("libx265", true, Optimisarr.Core.Verification.VmafAcceleration.None)]
    public void Local_encodes_keep_matching_server_verification_acceleration(
        string encoder,
        bool usedHardwareDecode,
        Optimisarr.Core.Verification.VmafAcceleration expected)
    {
        Assert.Equal(
            expected,
            QueueDispatcher.SelectServerVerificationAcceleration(
                encoder,
                usedHardwareDecode,
                encodedRemotely: false));
    }
}
