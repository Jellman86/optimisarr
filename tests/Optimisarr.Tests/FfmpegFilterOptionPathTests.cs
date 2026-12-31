using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class FfmpegFilterOptionPathTests
{
    [Fact]
    public void Plain_posix_path_is_unchanged()
    {
        const string path = "/var/lib/optimisarr/work/job-1/vmaf.json";
        Assert.Equal(path, FfmpegFilterOptionPath.Escape(path));
    }

    [Fact]
    public void Worker_log_template_placeholder_passes_through_unchanged()
    {
        Assert.Equal("{{log}}", FfmpegFilterOptionPath.Escape("{{log}}"));

        var command = QualityScoreCommandBuilder.Build(
            "{{distorted}}",
            "{{reference}}",
            "{{log}}",
            new QualityMeasurementContext(
                1920,
                1080,
                ReferenceIsHdr: false,
                HdrConvertedToSdr: false,
                ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion),
            threads: 4);

        Assert.Contains("log_path={{log}}:shortest=1:repeatlast=0", command.FilterGraph);
    }

    [Theory]
    [InlineData("/work/O'Brien/vmaf.json", @"/work/O\\\'Brien/vmaf.json")]
    [InlineData("/Volumes/vol:1/score:2.json", @"/Volumes/vol\\:1/score\\:2.json")]
    [InlineData("/work/dir with spaces/vmaf score.json", "/work/dir with spaces/vmaf score.json")]
    [InlineData("/work/a,b;c/[1]/vmaf[2].json", @"/work/a\,b\;c/\[1\]/vmaf\[2\].json")]
    [InlineData(@"/work/dir\sub/file\name.json", @"/work/dir\\\\sub/file\\\\name.json")]
    [InlineData(" /work/file.json ", @"\\\ /work/file.json\\\ ")]
    [InlineData("\t/work/file.json\r\n", "\\\\\\\t/work/file.json\\\\\\\r\\\\\\\n")]
    [InlineData("\u00a0\u200b/work/file.json\u200b\u00a0", "\u00a0\u200b/work/file.json\u200b\u00a0")]
    public void Posix_special_characters_are_escaped_for_both_ffmpeg_parser_passes(string input, string expected)
    {
        Assert.Equal(expected, FfmpegFilterOptionPath.Escape(input, windowsPathSeparators: false));
    }

    [Theory]
    [InlineData(@"C:\Users\O'Brien\vmaf.json", @"C\\:/Users/O\\\'Brien/vmaf.json")]
    [InlineData(@"C:\work\a,b;c\[1]\vmaf.json", @"C\\:/work/a\,b\;c/\[1\]/vmaf.json")]
    [InlineData(@"\\server\share\O'Brien\vmaf.json", @"//server/share/O\\\'Brien/vmaf.json")]
    public void Windows_paths_normalise_separators_and_escape_special_characters(string input, string expected)
    {
        Assert.Equal(expected, FfmpegFilterOptionPath.Escape(input));
    }

    [Fact]
    public void QualityScoreCommandBuilder_escapes_unusual_log_paths_for_both_cpu_and_cuda_graphs()
    {
        const string path = "/work/O'Brien [vol:1],a;b/vmaf.json";
        const string expected = @"log_path=/work/O\\\'Brien \[vol\\:1\]\,a\;b/vmaf.json:shortest=1:repeatlast=0";

        var cpu = QualityScoreCommandBuilder.Build(
            "/work/distorted.mkv",
            "/media/reference.mkv",
            path,
            new QualityMeasurementContext(
                1920,
                1080,
                ReferenceIsHdr: false,
                HdrConvertedToSdr: false,
                ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion),
            threads: 4);

        var cuda = QualityScoreCommandBuilder.Build(
            "/work/distorted.mkv",
            "/media/reference.mkv",
            path,
            new QualityMeasurementContext(
                1920,
                1080,
                ReferenceIsHdr: false,
                HdrConvertedToSdr: false,
                Acceleration: VmafAcceleration.Cuda,
                ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion),
            threads: 4);

        Assert.Contains(expected, cpu.FilterGraph);
        Assert.Contains(expected, cuda.FilterGraph);
    }

    [Fact]
    public void ImageQualityCommandBuilder_escapes_unusual_stats_file_paths()
    {
        var command = ImageQualityCommandBuilder.Build(
            "/work/out.webp",
            "/media/in.png",
            "/work/O'Brien [vol:1],a;b/ssim.log",
            new ImageQualityMeasurementContext(320, 240, ReferenceMayHaveAlpha: false));

        Assert.Contains(@"stats_file=/work/O\\\'Brien \[vol\\:1\]\,a\;b/ssim.log:shortest=1:repeatlast=0", command.FilterGraph);
    }
}
