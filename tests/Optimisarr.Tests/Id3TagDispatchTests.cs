using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

/// <summary>
/// The dispatcher puts a trimmed MP3's own tags back between its encode and its verification, so the
/// file verified is the file kept (#595).
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class Id3TagDispatchTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    private sealed record Splice(string SourcePath, string OutputPath, string Marker);

    private sealed class RecordingTags(string? problem) : MusicTagService
    {
        public List<Splice> Calls { get; } = [];

        public override Task<string?> SpliceId3TagsAsync(string sourcePath, string outputPath, string marker, CancellationToken cancellationToken)
        {
            Calls.Add(new(sourcePath, outputPath, marker));
            return Task.FromResult(problem);
        }
    }

    private static readonly AudioTrimPlan Trim = new(121_275, 584_325, 44_100, 16, -60);

    private async Task<List<Splice>> PrepareAsync(string extension, AudioTrimOnlyPlan plan, string? problem = null)
    {
        var tags = new RecordingTags(problem);
        var services = new ServiceCollection();
        services.AddSingleton<MusicTagService>(tags);
        await using var isolated = services.BuildServiceProvider();
        using var dispatcher = ActivatorUtilities.CreateInstance<QueueDispatcher>(api.Services,
            isolated.GetRequiredService<IServiceScopeFactory>());
        var spec = new TranscodeSpec("/music/Track" + extension, "/work/7/Track" + extension, null, null, null, false,
            Kind: MediaKind.Audio, AudioEncoder: plan.Encoder) { SilenceTrim = Trim, AudioTrimOnly = plan };
        var work = new QueueDispatcher.JobWork(spec, FfmpegCommandBuilder.Build(spec), null, null, false, false, null, null, null,
            false, null, false, 0, new OriginalSnapshot("/music/Track" + extension, 1000, 100, 1, 0, false, false, MediaKind.Audio),
            VerificationPolicy.Default, VideoQualityStrategy.Fixed, WorkPlacement.LocalOnly, null, false, 0, false, false);

        await dispatcher.PrepareOutputForVerificationAsync(7, work, default);
        return tags.Calls;
    }

    [Fact]
    public async Task A_trimmed_mp3_has_its_sources_tags_and_the_marker_put_back_before_it_is_verified()
    {
        var call = Assert.Single(await PrepareAsync(".mp3", new(AudioTrimOnlyMethod.StreamCopy, "mp3", null)));

        Assert.Equal("/music/Track.mp3", call.SourcePath);
        Assert.Equal("/work/7/Track.mp3", call.OutputPath);
        Assert.False(string.IsNullOrWhiteSpace(call.Marker));
    }

    [Fact]
    public async Task A_trimmed_mp3_whose_tags_could_not_be_put_back_fails_with_the_reason()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PrepareAsync(".mp3", new(AudioTrimOnlyMethod.StreamCopy, "mp3", null), problem: "the trimmed audio already has tags of its own"));

        Assert.Equal("The trimmed MP3's own tags could not be put back: the trimmed audio already has tags of its own.", error.Message);
    }

    [Fact]
    public async Task A_lossless_trim_keeps_the_tags_ffmpeg_copied() =>
        Assert.Empty(await PrepareAsync(".flac", new(AudioTrimOnlyMethod.LosslessReencode, "flac", "flac")));
}
