using Optimisarr.Api.Workers;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class WorkerCapabilityMappingTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"imageEncoders\":[\"../unsafe\"]}")]
    [InlineData("{\"audioMetricRevision\":\"unknown\"}")]
    public void Missing_or_corrupt_native_proof_does_not_break_legacy_capabilities(string? json)
    {
        var capabilities = new Worker { VideoEncoders = "libx265", PerceptualCapabilitiesJson = json }.ToCapabilities();
        Assert.Null(capabilities.Perceptual);
        Assert.Equal(["libx265"], capabilities.VideoEncoders);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"engines\":[{\"engine\":\"../unsafe\"}]}")]
    [InlineData("{\"engines\":[{\"engine\":\"realcugan\",\"models\":[],\"device\":{\"index\":0,\"name\":\"GPU\"}}]}")]
    public void Missing_or_corrupt_super_resolution_proof_only_keeps_the_worker_off_upscaling(string? json)
    {
        var capabilities = new Worker { VideoEncoders = "libx265", SuperResolutionCapabilitiesJson = json }.ToCapabilities();
        Assert.Null(capabilities.SuperResolution);
        Assert.Equal(["libx265"], capabilities.VideoEncoders);
    }

    [Fact]
    public void Super_resolution_proof_survives_storage_within_the_column_limit()
    {
        var models = Enumerable.Range(0, 16)
            .Select(_ => new WorkerSuperResolutionModelCapability(new string('m', 64), 4, [-1, 0, 1, 2, 3])).ToArray();
        var largest = new WorkerSuperResolutionCapabilities([.. Enumerable.Range(0, 4)
            .Select(_ => new WorkerSuperResolutionEngineCapability(new string('e', 64), models,
                new WorkerSuperResolutionVulkanDevice(64, new string('"', 160))))]);
        Assert.True(largest.Valid());

        var json = WorkerCapabilityMapping.WriteSuperResolution(largest);

        Assert.True(json!.Length <= 16384, $"{json.Length} characters");
        Assert.True(WorkerCapabilityMapping.ReadSuperResolution(json)!.Valid());
    }
}
