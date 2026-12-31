using System.Text.Json;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;

namespace Optimisarr.Tests;

/// <summary>
/// The super-resolution contract a worker receives: frozen by the server, sized to the worker's own
/// free scratch, naming only the GPU that worker proved, and carrying no path from either machine.
/// </summary>
public sealed class RemoteSuperResolutionPlannerTests
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    private static readonly SuperResolutionColour Bt709 = new("bt709", "tv", "bt709", "bt709", "bt709", RangeTagged: true);

    private static SuperResolutionOptions Options(string engine = "realesrgan", string model = RealEsrganEngine.DrawnVideoModel,
        int scale = 2, int noise = 0) =>
        SuperResolutionOptions.Defaults with { Enabled = true, EngineId = engine, Preset = model, Scale = scale, NoiseLevel = noise };

    private static WorkerSuperResolutionCapabilities Proof(int gpu = 1) => new(
        [new("realesrgan", [new(RealEsrganEngine.DrawnVideoModel, 2), new(RealEsrganEngine.DrawnVideoModel, 4)], new(gpu, "Test GPU"))]);

    private static TranscodeSpec Spec(string extension = ".mkv") => new(
        WorkerProtocol.InputPlaceholder, WorkerProtocol.OutputPlaceholder + extension, VideoCodec: "hevc", Crf: 20, Preset: "medium", TonemapToSdr: false);

    private static RemoteSuperResolutionPlan Plan(
        long freeScratch = 200 * GiB, int attachments = 0, string extension = ".mkv", int scale = 2, long sourceBytes = 2 * GiB,
        WorkerSuperResolutionCapabilities? proof = null, double videoStart = 0, SuperResolutionOptions? options = null) =>
        RemoteSuperResolutionPlanner.Plan(
            options ?? Options(scale: scale), proof ?? Proof(), Spec(extension), "libx265",
            new SuperResolutionSource(null, videoStart, attachments, 10, Bt709) { FrameRate = 23.976 },
            new PictureSize(1920, 1080), 23.976, expectedFrames: 34_000, sourceBytes, freeScratch, "optimisarr/test");

    [Fact]
    public void The_contract_names_the_workers_proved_gpu_and_only_placeholder_paths()
    {
        var assignment = Plan(proof: Proof(gpu: 3)).Assignment!;

        Assert.Equal(3, assignment.GpuIndex);
        Assert.Equal(new PictureSize(3840, 2160), assignment.ExpectedUpscaled);
        Assert.Equal(34_000, assignment.ExpectedFrames);
        Assert.Equal("{{input}}", assignment.DecoderArguments[assignment.DecoderArguments.ToList().IndexOf("-i") + 1]);
        Assert.Equal("{{output}}.mkv", assignment.EncoderArguments[^1]);
        Assert.Null(assignment.Finish);
        Assert.DoesNotContain(assignment.DecoderArguments.Concat(assignment.EncoderArguments), argument => argument.Contains('/') && !argument.StartsWith("optimisarr=", StringComparison.Ordinal));
        Assert.Null(assignment.Refusal(2 * GiB));
    }

    [Fact]
    public void Attachments_are_encoded_to_a_video_pass_and_copied_in_afterwards()
    {
        var assignment = Plan(attachments: 4).Assignment!;

        Assert.Equal("{{videoPass}}.mkv", assignment.EncoderArguments[^1]);
        Assert.Equal(SuperResolutionCommandBuilder.BuildAttachmentRemux("{{videoPass}}.mkv", "{{input}}", "{{output}}.mkv"), assignment.Finish!.Arguments);
        Assert.Equal(4, assignment.ExpectedAttachmentCount);
        Assert.True(assignment.Finish.ReadAllowanceSeconds > 0);
        // Both the video pass and the finished file exist while the attachments are copied in.
        Assert.True(assignment.RequiredScratchBytes > Plan().Assignment!.RequiredScratchBytes + 4 * 2 * GiB);
    }

    [Fact]
    public void Mp4_output_carries_no_attachments_so_it_has_no_second_pass()
    {
        var assignment = Plan(attachments: 4, extension: ".mp4").Assignment!;

        Assert.Null(assignment.Finish);
        Assert.Equal(0, assignment.ExpectedAttachmentCount);
        Assert.Equal("{{output}}.mp4", assignment.EncoderArguments[^1]);
    }

    [Fact]
    public void The_batch_shrinks_to_the_workers_scratch_and_the_job_is_refused_when_none_fits()
    {
        var roomy = Plan().Assignment!;
        var needed = 2 * GiB + 8 * GiB + 64 * MiB + WorkerScratchBudget.WorkerSuperResolutionReserveBytes + WorkerScratchBudget.WorkerSuperResolutionSlackBytes;
        var tight = Plan(freeScratch: needed + 700 * MiB).Assignment!;

        Assert.True(tight.FramesPerBatch < roomy.FramesPerBatch);
        Assert.InRange(tight.FramesPerBatch, SuperResolutionBatchPlan.MinimumFrames, SuperResolutionBatchPlan.MaximumFrames);
        Assert.True(tight.RequiredScratchBytes <= needed + 700 * MiB);
        var refused = Plan(freeScratch: needed + 50 * MiB);
        Assert.Null(refused.Assignment);
        Assert.Contains("working space", refused.Reason);
    }

    [Fact]
    public void An_engine_model_or_scale_the_worker_has_not_proved_is_refused()
    {
        Assert.Null(Plan(scale: 3).Assignment);
        Assert.Null(Plan(options: Options(model: RealEsrganEngine.LiveActionModel, scale: 4)).Assignment);
        Assert.Null(Plan(options: Options("realcugan", RealCuganModelCatalog.PresetMixed, 2, 1)).Assignment);
        Assert.Null(Plan(proof: new([new("realesrgan", [new(RealEsrganEngine.DrawnVideoModel, 2)], new(0, "llvmpipe", IsSoftware: true))])).Assignment);
    }

    [Fact]
    public void A_source_the_pipeline_cannot_reproduce_is_refused_before_any_contract_exists()
    {
        var plan = RemoteSuperResolutionPlanner.Plan(Options(), Proof(), Spec(), "libx265",
            new SuperResolutionSource("Super-resolution does not support rotated video.", 0, 0), new PictureSize(1920, 1080), 24, 100, GiB, 200 * GiB, null);

        Assert.Null(plan.Assignment);
        Assert.True(plan.SourceUnsuitable);
        Assert.Contains("rotated", plan.Reason);
    }

    [Fact]
    public void The_contract_survives_the_wire()
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var sent = Plan(attachments: 2, videoStart: -0.021).Assignment!;

        var received = JsonSerializer.Deserialize<RemoteSuperResolutionAssignment>(JsonSerializer.Serialize(sent, json), json)!;

        Assert.Equal(sent.EncoderArguments, received.EncoderArguments);
        Assert.Equal(sent.Finish!.Arguments, received.Finish!.Arguments);
        Assert.Equal(sent.ExpectedUpscaled, received.ExpectedUpscaled);
        Assert.Null(received.Refusal(2 * GiB));
    }

    public static TheoryData<string, Func<RemoteSuperResolutionAssignment, RemoteSuperResolutionAssignment>> Tampered => new()
    {
        { "unknown engine", a => a with { Engine = "waifu2x" } },
        { "unknown model", a => a with { Model = "../../etc" } },
        { "impossible scale", a => a with { Scale = 9 } },
        { "size that is not the scaled source", a => a with { ExpectedUpscaled = new PictureSize(1920, 1080) } },
        { "empty source picture", a => a with { SourcePicture = new PictureSize(0, 0), ExpectedUpscaled = new PictureSize(0, 0) } },
        { "missing source picture", a => a with { SourcePicture = null! } },
        { "enormous source picture", a => a with { SourcePicture = new PictureSize(40_000, 40_000), ExpectedUpscaled = new PictureSize(80_000, 80_000) } },
        { "negative GPU", a => a with { GpuIndex = -1 } },
        { "tile outside the engine's range", a => a with { TileSize = 7 } },
        { "thread text", a => a with { ThreadSpec = "1:2:2 -v" } },
        { "batch over the maximum", a => a with { FramesPerBatch = 100_000 } },
        { "batch bytes understated", a => a with { WorstCaseBatchBytes = 1 } },
        { "scratch understated", a => a with { RequiredScratchBytes = 1 } },
        { "no frames", a => a with { ExpectedFrames = 0 } },
        { "infinite frame rate", a => a with { FrameRate = double.PositiveInfinity } },
        { "missing decoder", a => a with { DecoderArguments = null! } },
        { "missing encoder", a => a with { EncoderArguments = [] } },
        { "attachments without a finish", a => a with { ExpectedAttachmentCount = 3 } },
        { "unbounded read allowance", a => a with { ExpectedAttachmentCount = 1, Finish = new(["-y"], double.NaN), RequiredScratchBytes = long.MaxValue } },
    };

    [Theory]
    [MemberData(nameof(Tampered))]
    public void A_malformed_contract_is_refused_whole(string what, Func<RemoteSuperResolutionAssignment, RemoteSuperResolutionAssignment> tamper)
    {
        Assert.False(string.IsNullOrWhiteSpace(tamper(Plan().Assignment!).Refusal(2 * GiB)), what);
    }

    [Fact]
    public void Absurd_sizes_fail_closed_instead_of_wrapping()
    {
        Assert.Null(WorkerScratchBudget.PlanSuperResolution(long.MaxValue, new PictureSize(1920, 1080), 4, true, long.MaxValue));
        Assert.Null(WorkerScratchBudget.RequiredSuperResolutionBytes(long.MaxValue, 4, long.MaxValue, true));
        Assert.Null(WorkerScratchBudget.PlanSuperResolution(GiB, new PictureSize(1920, 1080), 2, false, 0));
    }
}
