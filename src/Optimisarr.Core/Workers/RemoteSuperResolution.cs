using System.Text.Json.Serialization;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Core.Workers;

/// <summary>
/// The stream copy that adds the source's attachments once the upscaled video pass is encoded. FFmpeg
/// reads the whole source before it writes anything, so it may be silent for the read allowance.
/// </summary>
public sealed record RemoteSuperResolutionFinish(IReadOnlyList<string> Arguments, double ReadAllowanceSeconds);

/// <summary>
/// One super-resolution job as a worker receives it (protocol 18), frozen when the server offered it.
///
/// <para>The FFmpeg stages are argument arrays whose only files are the placeholders in
/// <see cref="WorkerProtocol"/>. The engine's command is never sent: the worker builds it from the
/// engine, model, scale and options named here, with its own binary, its own models and the device it
/// proved. <see cref="TileSize"/> and <see cref="ThreadSpec"/> are null while the server has no setting
/// for them: the tile size then stays at the engine's default, and the worker chooses the threads to
/// suit its own processors.</para>
/// </summary>
public sealed record RemoteSuperResolutionAssignment(
    string Engine,
    string Model,
    int Scale,
    int NoiseLevel,
    int? TileSize,
    string? ThreadSpec,
    int GpuIndex,
    IReadOnlyList<string> DecoderArguments,
    IReadOnlyList<string> EncoderArguments,
    RemoteSuperResolutionFinish? Finish,
    PictureSize SourcePicture,
    PictureSize ExpectedUpscaled,
    int? ExpectedFrames,
    double FrameRate,
    int ExpectedAttachmentCount,
    int FramesPerBatch,
    long WorstCaseBatchBytes,
    long RequiredScratchBytes)
{
    /// <summary>The largest side accepted. It is far past 8K, and keeps every size calculation small.</summary>
    public const int MaximumSourceSide = 16_384;
    private const int MaximumArguments = 256;
    private const int MaximumArgumentLength = 4096;

    [JsonIgnore]
    public SuperResolutionRequirement Requirement => new(Engine, Model, Scale, NoiseLevel);

    /// <summary>The engine run this describes, on the machine holding these files.</summary>
    public SuperResolutionOptions OptionsFor(string binaryPath, string modelsPath) => new(
        Enabled: true, Model, Scale, NoiseLevel, $"gpu:{GpuIndex}", binaryPath, modelsPath, Engine, TileSize, ThreadSpec);

    /// <summary>
    /// Why this contract cannot be run, or null. The server checks what it is about to send and the
    /// worker checks what it received, so neither relies on the other's arithmetic. The argument
    /// arrays are checked token by token on the worker, which is the machine they could harm.
    /// </summary>
    public string? Refusal(long sourceBytes)
    {
        if (SuperResolutionEngines.Find(Engine) is null) return "The super-resolution engine is unknown.";
        if (OptionsFor(string.Empty, string.Empty).Validate() is [var problem, ..]) return problem.Message;
        if (GpuIndex > WorkerSuperResolutionVulkanDevice.MaximumIndex) return "The Vulkan device is out of range.";
        if (SourcePicture is not { Width: > 0 and <= MaximumSourceSide, Height: > 0 and <= MaximumSourceSide }
            || ExpectedUpscaled != new PictureSize(SourcePicture.Width * Scale, SourcePicture.Height * Scale))
            return "The upscaled picture is not the source picture at the chosen scale.";
        if (ExpectedFrames is <= 0 || !double.IsFinite(FrameRate) || FrameRate is <= 0 or > 1000)
            return "The picture count or frame rate is out of range.";
        if (!Bounded(DecoderArguments) || !Bounded(EncoderArguments) || Finish is not null && !Bounded(Finish.Arguments))
            return "An FFmpeg stage is missing or too long.";
        if (ExpectedAttachmentCount is < 0 or > 10_000 || Finish is null != (ExpectedAttachmentCount == 0))
            return "The attachments and the stage that copies them disagree.";
        if (Finish is { } finish && !(double.IsFinite(finish.ReadAllowanceSeconds) && finish.ReadAllowanceSeconds is >= 0 and <= 7 * 86_400))
            return "The attachment copy's read allowance is out of range.";
        if (FramesPerBatch is < SuperResolutionBatchPlan.MinimumFrames or > SuperResolutionBatchPlan.MaximumFrames
            || WorstCaseBatchBytes != FramesPerBatch * SuperResolutionBatchPlan.WorstCaseBytesPerFrame(SourcePicture, Scale)
            || WorstCaseBatchBytes > SuperResolutionBatchPlan.BudgetBytes)
            return "The batch does not match its size limit.";
        return WorkerScratchBudget.RequiredSuperResolutionBytes(sourceBytes, Scale, WorstCaseBatchBytes, Finish is not null) == RequiredScratchBytes
            ? null
            : "The working space does not match the source, the upscaled file and one batch.";
    }

    private static bool Bounded(IReadOnlyList<string>? arguments) =>
        arguments is { Count: > 0 and <= MaximumArguments }
        && arguments.All(argument => argument is { Length: <= MaximumArgumentLength });
}

/// <summary>
/// A contract a worker can run, or why there is none. <see cref="SourceUnsuitable"/> marks a refusal no
/// machine would answer differently, so the job must end rather than be offered again.
/// </summary>
public sealed record RemoteSuperResolutionPlan(RemoteSuperResolutionAssignment? Assignment, string? Reason, bool SourceUnsuitable = false);

/// <summary>
/// Freezes a super-resolution job for one worker. The commands come from the builders the server
/// uses for its own run, with placeholders for paths, so there is one encode contract and not two.
/// </summary>
public static class RemoteSuperResolutionPlanner
{
    public static RemoteSuperResolutionPlan Plan(
        SuperResolutionOptions options,
        WorkerSuperResolutionCapabilities? capabilities,
        TranscodeSpec spec,
        string videoEncoder,
        SuperResolutionSource source,
        PictureSize sourcePicture,
        double frameRate,
        int? expectedFrames,
        long sourceBytes,
        long freeScratchBytes,
        string? optimisedMarker)
    {
        if (source.Refusal is { } unsuitable)
            return new(null, unsuitable + " Leave the file to the normal pipeline.", SourceUnsuitable: true);
        var need = SuperResolutionRequirement.For(options);
        if (capabilities?.ProofFor(need) is not { } proof)
            return new(null, $"The worker has not proved {options.RunDescription} on a Vulkan GPU.");

        var extension = Path.GetExtension(spec.OutputPath);
        // MP4 cannot hold attachments, so only Matroska needs the second pass that copies them.
        var attachments = extension.ToLowerInvariant() is ".mp4" or ".m4v" or ".mov" ? 0 : source.AttachmentCount;
        if (WorkerScratchBudget.PlanSuperResolution(sourceBytes, sourcePicture, options.Scale, attachments > 0, freeScratchBytes) is not { } batch)
            return new(null, "The worker does not have enough working space for the source, the upscaled file and one batch of pictures.");

        var videoPass = attachments > 0 ? WorkerProtocol.VideoPassPlaceholder + extension : null;
        // The worker decides its own thread use, so neither stage carries this server's limit.
        var assignment = new RemoteSuperResolutionAssignment(
            options.EngineId, options.Preset, options.Scale, options.NoiseLevel, options.TileSize, options.ThreadSpec, proof.Device.Index,
            SuperResolutionCommandBuilder.BuildDecoder(spec.InputPath, 0, source.BitDepth, source.Colour!),
            SuperResolutionCommandBuilder.BuildEncoder(spec, videoEncoder, frameRate, 0, optimisedMarker, source.VideoStartSeconds,
                source.BitDepth, source.Colour!, source.PixelAspect, videoPass),
            videoPass is null ? null : new(
                SuperResolutionCommandBuilder.BuildAttachmentRemux(videoPass, spec.InputPath, spec.OutputPath),
                SuperResolutionFinish.AllowanceFor(sourceBytes).TotalSeconds),
            sourcePicture, options.UpscaledSize(sourcePicture)!, expectedFrames, frameRate, attachments,
            batch.FramesPerBatch, batch.WorstCaseBatchBytes, batch.RequiredScratchBytes);
        // Nothing in that check depends on which worker asked, so no other worker would be offered it either.
        return assignment.Refusal(sourceBytes) is { } refusal ? new(null, refusal, SourceUnsuitable: true) : new(assignment, null);
    }
}
