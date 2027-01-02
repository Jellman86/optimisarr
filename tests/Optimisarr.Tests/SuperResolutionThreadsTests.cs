using Optimisarr.Api.Queue;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Tests;

public sealed class SuperResolutionThreadsTests
{
    private static readonly PictureSize FourK = new(3840, 2160);

    [Theory]
    [InlineData(1, "1:2:2")]
    [InlineData(4, "1:2:2")]
    [InlineData(8, "1:2:4")]
    [InlineData(12, "1:2:6")]
    [InlineData(16, "1:2:8")]
    [InlineData(64, "1:2:8")]
    public void Pictures_are_saved_on_half_the_processors_and_never_fewer_than_the_engine_would(int processors, string expected)
    {
        Assert.Equal(expected, SuperResolutionThreads.For(processors, FourK));
        Assert.True(SuperResolutionOptions.IsValidThreadSpec(expected));
    }

    [Theory]
    [InlineData(1920, 1080, "1:2:8")]
    [InlineData(5120, 2880, "1:2:4")]
    [InlineData(7680, 4320, "1:2:2")]
    [InlineData(15360, 8640, "1:2:2")]
    public void Larger_pictures_are_saved_fewer_at_a_time_because_each_takes_more_memory(int width, int height, string expected) =>
        Assert.Equal(expected, SuperResolutionThreads.For(32, new PictureSize(width, height)));

    [Fact]
    public void An_operators_own_setting_and_the_CPU_mode_are_left_alone()
    {
        var options = SuperResolutionOptions.Defaults;

        Assert.Equal("1:2:4", SuperResolutionThreads.Apply(options with { Device = "gpu:0" }, FourK, 8).ThreadSpec);
        Assert.Equal("1:2:4", SuperResolutionThreads.Apply(options with { Device = "auto" }, FourK, 8).ThreadSpec);
        Assert.Equal("2:1:3", SuperResolutionThreads.Apply(options with { ThreadSpec = "2:1:3" }, FourK, 8).ThreadSpec);
        Assert.Null(SuperResolutionThreads.Apply(options with { Device = "cpu" }, FourK, 8).ThreadSpec);
    }

    [Theory]
    [InlineData(16, 0, "1:2:8")]
    [InlineData(16, 2, "1:2:2")]
    [InlineData(16, 6, "1:2:3")]
    [InlineData(16, 64, "1:2:8")]
    [InlineData(4, 16, "1:2:2")]
    public void A_CPU_limit_counts_as_the_number_of_processors_but_never_as_more_than_there_are(
        int processors, int cpuThreadLimit, string expected) =>
        Assert.Equal(expected, SuperResolutionThreads.Apply(Gpu, FourK, processors, cpuThreadLimit).ThreadSpec);

    [Theory]
    [InlineData("realcugan", 0, "1:2:8")]
    [InlineData("realesrgan", 0, "1:2:8")]
    [InlineData("realesrgan", 6, "1:2:3")]
    public void The_servers_engine_command_carries_the_threads(string engine, int cpuThreadLimit, string expected)
    {
        var options = Gpu with { EngineId = engine, Preset = SuperResolutionEngines.Find(engine)!.Presets[0], Scale = SuperResolutionEngines.Find(engine)!.Scales[^1] };
        var arguments = QueueDispatcher.EngineCommand(options, "/models", FourK, 16, cpuThreadLimit)("/in", "/out").ToList();

        Assert.Equal(expected, arguments[arguments.IndexOf("-j") + 1]);
        Assert.Contains("/in", arguments);
        Assert.Contains("/out", arguments);
    }

    private static readonly SuperResolutionOptions Gpu = SuperResolutionOptions.Defaults with { Device = "gpu:0" };
}
