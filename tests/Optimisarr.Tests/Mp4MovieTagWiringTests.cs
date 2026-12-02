using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;
using static Optimisarr.Tests.Mp4TagFixtures;

namespace Optimisarr.Tests;

/// <summary>
/// An MP4-family video written from an MP4-family source gets the source's own tags and cover art on
/// this server, before it is verified, so the file verified is the file kept (#598).
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class Mp4MovieTagWiringTests(AdminTokenAuthEndpointTests.TokenedApi api) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-movie-tags-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static Mp4MovieTags Tags(string path) =>
        Mp4MovieTagReader.Read(new MusicTagBytes(File.ReadAllBytes(path))).Tags ?? throw new Xunit.Sdk.XunitException("unreadable");

    private static readonly byte[] Tagged = Video(
        Box("udta", ItunesMeta(Text("©nam", "Film"), Box("stik", DataBox(21, [10])), Box("covr", DataBox(13, Jpeg)), Text("©too", "HandBrake"))),
        AppleKeysMeta(("com.apple.quicktime.make", 1, "Apple"u8.ToArray())));

    [Fact]
    public async Task The_sources_tags_replace_ffmpegs_and_the_samples_stay_where_they_were()
    {
        var source = Write("Film.mp4", Tagged);
        var encoded = Video(Box("udta", ItunesMeta(Text("©nam", "Film"), Text("©too", "Lavf61.7.103"))));
        var output = Write("Film.opt.mp4", encoded);

        var problem = await new MusicTagService().CopyMovieTagsAsync(source, output, "1.2.3", default);

        Assert.Null(problem);
        var moov = (int)Tags(output).MoovOffset;
        Assert.Equal(encoded.AsSpan(0, moov).ToArray(), File.ReadAllBytes(output).AsSpan(0, moov).ToArray());
        Assert.Equal(["©nam", "stik", "covr", "©too", "----:com.optimisarr:optimisarr"], Tags(output).Items.Select(item => item.Key));
        Assert.Equal(Tags(source).KeptBoxes, Tags(output).KeptBoxes);
        Assert.Null(Mp4MovieTagCarryOver.Problem(await new MusicTagService().ReadMovieTagsAsync(source, default),
            await new MusicTagService().ReadMovieTagsAsync(output, default)));
        Assert.Equal(Tagged, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task A_file_whose_movie_box_comes_before_its_samples_is_left_as_it_is()
    {
        var bytes = (byte[])[.. VideoFtyp, .. Moov(), .. Mdat];
        var output = Write("Film.opt.mp4", bytes);

        var problem = await new MusicTagService().CopyMovieTagsAsync(Write("Film.mp4", Tagged), output, "1.2.3", default);

        Assert.Equal("the new file's movie box is not at the end of the file", problem);
        Assert.Equal(bytes, File.ReadAllBytes(output));
    }

    [Fact]
    public async Task Unreadable_source_tags_leave_the_new_file_as_it_is()
    {
        var encoded = Video();
        var output = Write("Film.opt.mp4", encoded);

        var problem = await new MusicTagService().CopyMovieTagsAsync(Write("Film.mp4", Video(FullBox("meta", Handler("ID32")))), output, "1.2.3", default);

        Assert.StartsWith("the original's tags could not be read", problem);
        Assert.Equal(encoded, File.ReadAllBytes(output));
    }

    private sealed class RecordingTags(string? problem) : MusicTagService
    {
        public List<(string Source, string Output, string Marker)> Calls { get; } = [];

        public override Task<string?> CopyMovieTagsAsync(string sourcePath, string outputPath, string marker, CancellationToken cancellationToken)
        {
            Calls.Add((sourcePath, outputPath, marker));
            return Task.FromResult(problem);
        }
    }

    private async Task<List<(string Source, string Output, string Marker)>> PrepareAsync(TranscodeSpec spec, string? problem = null)
    {
        var tags = new RecordingTags(problem);
        var services = new ServiceCollection();
        services.AddSingleton<MusicTagService>(tags);
        await using var isolated = services.BuildServiceProvider();
        using var dispatcher = ActivatorUtilities.CreateInstance<QueueDispatcher>(api.Services,
            isolated.GetRequiredService<IServiceScopeFactory>());
        var work = new QueueDispatcher.JobWork(spec, FfmpegCommandBuilder.Build(spec), null, null, false, false, null, null, null,
            false, null, false, 0, new OriginalSnapshot(spec.InputPath, 1000, 100, 1, 0, false, false, MediaKind.Video),
            VerificationPolicy.Default, VideoQualityStrategy.Fixed, WorkPlacement.LocalOnly, null, false, 0, false, false);

        await dispatcher.PrepareOutputForVerificationAsync(7, work, default);
        return tags.Calls;
    }

    private static TranscodeSpec Spec(bool copies) =>
        new TranscodeSpec("/films/Film.mp4", "/work/7/Film.mp4", "hevc", 23, "medium", false) { CopiesSourceMp4Tags = copies };

    [Fact]
    public async Task An_mp4_video_from_an_mp4_source_has_its_tags_copied_before_it_is_verified()
    {
        var call = Assert.Single(await PrepareAsync(Spec(copies: true)));

        Assert.Equal("/films/Film.mp4", call.Source);
        Assert.Equal("/work/7/Film.mp4", call.Output);
        Assert.False(string.IsNullOrWhiteSpace(call.Marker));
    }

    [Fact]
    public async Task Other_videos_keep_the_tags_ffmpeg_wrote() =>
        Assert.Empty(await PrepareAsync(Spec(copies: false)));

    [Fact]
    public async Task Tags_that_cannot_be_copied_stop_the_job_with_the_reason()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Spec(copies: true), "the original's tags could not be read: x"));

        Assert.Contains("the original's tags could not be read: x", error.Message);
    }

    // Decided once the container is final and the tags have been read, before any work (#598 review).
    [Fact]
    public void Cover_art_that_would_not_come_through_stops_the_job_before_any_work()
    {
        var copied = Spec(copies: true);
        var matroska = copied with { OutputPath = "/work/7/Film.mkv" };

        Assert.Null(QueueDispatcher.CoverArtRefusal(copied, sourcePictures: 1, mp4TagRefusal: null));
        Assert.Null(QueueDispatcher.CoverArtRefusal(Spec(copies: false), sourcePictures: 0, mp4TagRefusal: "x"));
        Assert.Equal("Embedded cover art — its tags can't be read exactly (x), so the file is left untouched (#598)",
            QueueDispatcher.CoverArtRefusal(Spec(copies: false), sourcePictures: 1, mp4TagRefusal: "its tags can't be read exactly (x)"));
        // A subtitle timeline or copied audio moved the output into Matroska after the tags were read.
        Assert.Equal("Embedded cover art — only an MP4, M4V or MOV written into MP4 or MOV can keep it, so the file is left untouched (#598)",
            QueueDispatcher.CoverArtRefusal(matroska, sourcePictures: 1, mp4TagRefusal: null));
    }
}
