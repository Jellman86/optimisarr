using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;

namespace Optimisarr.Tests;

/// <summary>What counts as proof that a worker can upscale, and which workers a job may reach.</summary>
public sealed class WorkerSuperResolutionCapabilitiesTests
{
    private static readonly SuperResolutionRequirement Need = new("realcugan", "mixed", 2, 1);

    private static WorkerSuperResolutionCapabilities Proof(bool software = false, params int[] noise) =>
        new([new("realcugan", [new("mixed", 2, noise.Length == 0 ? [0, 1] : noise)], new(0, software ? "llvmpipe (LLVM 20)" : "Test GPU", software))]);

    private static WorkerCapabilities Worker(int protocol = WorkerProtocol.Current, WorkerSuperResolutionCapabilities? proof = null) => new(
        "linux", "x64", ["libx265", "hevc_qsv"], ["aac"], [], VmafCapability.None, 1L << 40, 1, ProtocolVersion: protocol, SuperResolution: proof);

    private static JobRequirements Job(string encoder = "libx265") =>
        new(encoder, null, null, VmafCapability.None, 1024, SuperResolution: Need);

    [Fact]
    public void Protocol_eighteen_introduces_super_resolution_and_older_workers_stay_supported()
    {
        Assert.Equal(18, WorkerProtocol.SuperResolutionVersion);
        Assert.True(WorkerProtocol.Current >= WorkerProtocol.SuperResolutionVersion);
        Assert.Equal(17, WorkerProtocol.Negotiate(1, 17).AgreedVersion);
        Assert.Equal(18, WorkerProtocol.MinimumForAssignment(["-c:v:0", "libx265"], Optimisarr.Core.Domain.MediaKind.Video, "vmaf_v1.0.16_3d0h", false, superResolution: true));
        Assert.Equal(1, WorkerProtocol.MinimumForAssignment(["-c:v:0", "libx265"], Optimisarr.Core.Domain.MediaKind.Video, "vmaf_v1.0.16_3d0h", false));
    }

    [Fact]
    public void A_proved_current_worker_matches()
    {
        Assert.True(WorkerCapabilityMatcher.Match(Worker(proof: Proof()), Job()).Accepted);
    }

    [Fact]
    public void An_older_unproved_or_software_rendered_worker_never_matches()
    {
        Assert.False(WorkerCapabilityMatcher.Match(Worker(protocol: 17, proof: Proof()), Job()).Accepted);
        Assert.False(WorkerCapabilityMatcher.Match(Worker(), Job()).Accepted);
        Assert.False(WorkerCapabilityMatcher.Match(Worker(proof: Proof(software: true)), Job()).Accepted);
        Assert.False(WorkerCapabilityMatcher.Match(Worker(proof: new([])), Job()).Accepted);
    }

    [Fact]
    public void A_denoise_level_that_was_not_proved_is_not_assumed()
    {
        Assert.False(Proof(noise: [0, 3]).Supports(Need));
        Assert.True(Proof(noise: [1]).Supports(Need));
    }

    [Fact]
    public void An_encoder_the_reassembly_cannot_use_is_refused_even_when_the_worker_has_it()
    {
        Assert.False(WorkerCapabilityMatcher.Match(Worker(proof: Proof()), Job("hevc_qsv")).Accepted);
    }

    [Fact]
    public void An_unsupported_gpu_encoder_gives_way_to_the_workers_software_encoder()
    {
        var chosen = WorkerEncoderCatalogue.SelectForSuperResolution("hevc", Optimisarr.Core.Queue.EncoderMode.Auto,
            ["hevc_qsv", "hevc_amf", "libx265"], WorkerProtocol.Current);
        Assert.Equal("libx265", chosen.EncoderName);
        Assert.False(WorkerEncoderCatalogue.SelectForSuperResolution("hevc", Optimisarr.Core.Queue.EncoderMode.Auto,
            ["hevc_qsv"], WorkerProtocol.Current).Succeeded);
    }

    [Fact]
    public void Malformed_or_oversized_proof_is_not_valid()
    {
        WorkerSuperResolutionVulkanDevice gpu = new(0, "Test GPU");
        Assert.True(Proof().Valid());
        Assert.True(new WorkerSuperResolutionCapabilities([]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities(null!).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([null!]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("realcugan", [], gpu)]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("realcugan", [new("mixed", 2, [1])], null!)]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("../engine", [new("mixed", 2, [1])], gpu)]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("realcugan", [new("mixed", 99, [1])], gpu)]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("realcugan", [new("mixed", 2, [1])], gpu with { Name = "GPU\r\nforged log line" })]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities([new("realcugan", [new("mixed", 2, [1])], gpu with { Name = new string('x', 500) })]).Valid());
        Assert.False(new WorkerSuperResolutionCapabilities(Enumerable.Repeat(Proof().Engines[0], 50).ToList()).Valid());
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(4, 16)]
    public void The_candidate_estimate_grows_with_the_picture(int scale, int multiple)
    {
        const long source = 3L * 1024 * 1024 * 1024;
        Assert.Equal(multiple * source + 64L * 1024 * 1024, CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(source, scale));
    }

    [Fact]
    public void An_upscaled_candidate_may_be_uploaded_at_its_full_estimate()
    {
        const long source = 20L * 1024 * 1024 * 1024;
        var contract = new CandidateUploadContract(source, RequireSizeReduction: false, DurationSeconds: 60, Width: 1920, Height: 1080, FrameRate: 24);
        var ordinary = CandidateUploadBudget.Compute(contract)!;
        var upscaled = CandidateUploadBudget.Compute(contract with { SuperResolutionScale = 4 })!;

        Assert.True(upscaled.MaxBytes >= CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(source, 4));
        Assert.True(upscaled.MaxBytes > ordinary.MaxBytes);
        Assert.True(upscaled.MaxBytes <= CandidateUploadBudget.AbsoluteCeilingBytes);
    }
}
