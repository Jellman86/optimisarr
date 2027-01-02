using System.Net;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Session;
using Optimisarr.Sidecar.Linux;

namespace Optimisarr.Sidecar.Linux.Tests;

public sealed class ArrivingJobTests
{
    private readonly Server _server = new();

    private Task<JobOutcome?> Arrive(long freeBytes, long sourceBytes = 1000, long? required = null, long? maxCandidateBytes = null)
    {
        var assignment = new Assignment(Guid.NewGuid(), 1, "Film", sourceBytes, "libx265", "Cpu", DateTimeOffset.UtcNow.AddMinutes(5), 30, [], ".mkv",
            new QualityRequirement(false, "", 1, false, 0, 0, []), MaxCandidateBytes: maxCandidateBytes) { RequiredScratchBytes = required };
        return ArrivingJob.RefuseAsync(new SidecarClient(new HttpClient(_server)), new("https://server.example.com", "secret", 7), assignment, freeBytes, CancellationToken.None);
    }

    [Fact]
    public async Task Free_space_between_one_and_a_half_and_twice_the_source_does_not_loop_with_the_server()
    {
        // The server offers any ordinary job when free space meets WorkerScratchBudget.RequiredBytes (1.5x source).
        // Asking for 2x here caused the server to offer it and this worker to hand it back every ten minutes.
        const long sourceBytes = 1000;
        const long freeBytes = 1750;
        var serverNeeds = WorkerScratchBudget.RequiredBytes(sourceBytes, null, null)!.Value;
        var capabilities = new WorkerCapabilities(
            "linux", "x64", ["libx265"], ["aac"], [], VmafCapability.Cpu, freeBytes, MaxConcurrency: 1,
            ProtocolVersion: Optimisarr.Sidecar.Core.Session.WorkerProtocol.Maximum);
        var requirements = new JobRequirements("libx265", "aac", null, VmafCapability.Cpu, serverNeeds);

        Assert.True(WorkerCapabilityMatcher.Match(capabilities, requirements).Accepted);
        Assert.Null(await Arrive(freeBytes, sourceBytes: sourceBytes));
        Assert.Empty(_server.HandBacks);
    }

    [Theory]
    [InlineData(1499, null)]
    [InlineData(2999, 3000L)]
    public async Task A_job_that_no_longer_fits_goes_back_as_lack_of_space_and_not_as_a_refusal_of_the_file(long free, long? required)
    {
        // The server counts a plain release against the file: three workers doing so end its offers.
        var outcome = await Arrive(free, required: required);

        Assert.True(outcome!.CapacityBlocked);
        Assert.Equal(["capacity-unavailable"], _server.HandBacks);
    }

    [Theory]
    [InlineData(0, null, null)]
    [InlineData(-1, null, null)]
    [InlineData(long.MinValue, null, null)]
    [InlineData(-1, 3000L, null)]
    [InlineData(1000, 0L, null)]
    [InlineData(1000, -1L, null)]
    [InlineData(1000, null, 0L)]
    [InlineData(1000, null, -1L)]
    [InlineData(long.MaxValue, null, null)]
    public async Task A_size_that_cannot_be_right_goes_back_as_a_refusal(long sourceBytes, long? required, long? maxCandidateBytes)
    {
        var outcome = await Arrive(long.MaxValue - 1, sourceBytes, required, maxCandidateBytes);

        Assert.False(outcome!.Delivered);
        Assert.False(outcome.CapacityBlocked);
        Assert.Equal(["release"], _server.HandBacks);
    }

    [Theory]
    [InlineData(1500, null)]
    [InlineData(3000, 3000L)]
    public async Task A_job_that_just_fits_is_started(long free, long? required)
    {
        Assert.Null(await Arrive(free, required: required));
        Assert.Empty(_server.HandBacks);
    }

    private sealed class Server : HttpMessageHandler
    {
        public readonly List<string> HandBacks = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HandBacks.Add(request.RequestUri!.Segments[^1]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }
}
