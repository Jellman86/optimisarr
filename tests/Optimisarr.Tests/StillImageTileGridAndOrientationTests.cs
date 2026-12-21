using System.Diagnostics;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class StillImageTileGridAndOrientationTests
{
    private const string AppleHeicPortraitProbeJson = """
    {
      "stream_groups": [
        {
          "index": 0,
          "id": "0x31",
          "nb_streams": 48,
          "type": "Tile Grid",
          "components": [
            {
              "nb_tiles": 48,
              "coded_width": 4096,
              "coded_height": 3072,
              "horizontal_offset": 0,
              "vertical_offset": 0,
              "width": 4032,
              "height": 3024,
              "subcomponents": [
                { "stream_index": 0, "tile_horizontal_offset": 0, "tile_vertical_offset": 0 }
              ]
            }
          ],
          "disposition": { "default": 1, "dependent": 0 },
          "side_data_list": [
            { "side_data_type": "Display Matrix", "rotation": -90 }
          ]
        },
        {
          "index": 1,
          "id": "0x3e",
          "nb_streams": 12,
          "type": "Tile Grid",
          "components": [
            { "nb_tiles": 12, "width": 2016, "height": 1512 }
          ],
          "disposition": { "default": 0, "dependent": 1 }
        }
      ],
      "streams": [
        {
          "index": 0,
          "codec_type": "video",
          "codec_name": "hevc",
          "width": 512,
          "height": 512,
          "pix_fmt": "yuvj420p",
          "nb_frames": "1"
        },
        {
          "index": 62,
          "codec_type": "video",
          "codec_name": "hevc",
          "width": 416,
          "height": 312,
          "pix_fmt": "yuvj420p",
          "nb_frames": "1"
        }
      ],
      "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2" }
    }
    """;

    [Fact]
    public void Parse_reads_full_tile_grid_dimensions_and_swaps_for_portrait_rotation()
    {
        var result = MediaProbeService.Parse(AppleHeicPortraitProbeJson, ".heic");

        Assert.True(result.Success);
        Assert.Equal(MediaKind.Image, result.MediaKind);
        Assert.Equal(0, result.TileGridStreamGroupIndex);
        Assert.True(result.DisplayMatrixSeen);
        Assert.Equal(3024, result.Width);
        Assert.Equal(4032, result.Height);
        Assert.Equal("hevc", result.VideoCodec);
    }

    [Fact]
    public void Parse_reads_landscape_tile_grid_dimensions_without_rotation()
    {
        var json = AppleHeicPortraitProbeJson.Replace("\"rotation\": -90", "\"rotation\": 0");

        var result = MediaProbeService.Parse(json, ".heic");

        Assert.True(result.Success);
        Assert.Equal(0, result.TileGridStreamGroupIndex);
        Assert.True(result.DisplayMatrixSeen);
        Assert.Equal(4032, result.Width);
        Assert.Equal(3024, result.Height);
    }

    [Fact]
    public void Parse_does_not_swap_tile_grid_dimensions_for_180_degree_rotation()
    {
        var json = AppleHeicPortraitProbeJson.Replace("\"rotation\": -90", "\"rotation\": 180");

        var result = MediaProbeService.Parse(json, ".heic");

        Assert.Equal(4032, result.Width);
        Assert.Equal(3024, result.Height);
        Assert.True(result.DisplayMatrixSeen);
    }

    [Fact]
    public void Parse_selects_default_tile_grid_even_when_not_index_zero()
    {
        const string json = """
        {
          "stream_groups": [
            {
              "index": 0,
              "type": "Tile Grid",
              "components": [ { "width": 2016, "height": 1512, "subcomponents": [ { "stream_index": 0 } ] } ],
              "disposition": { "default": 0, "dependent": 1 }
            },
            {
              "index": 1,
              "type": "Tile Grid",
              "components": [ { "width": 5712, "height": 4284, "subcomponents": [ { "stream_index": 12 } ] } ],
              "disposition": { "default": 1, "dependent": 0 },
              "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": 90 } ]
            }
          ],
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "hevc", "width": 512, "height": 512, "pix_fmt": "gray" },
            { "index": 12, "codec_type": "video", "codec_name": "hevc", "width": 640, "height": 896, "pix_fmt": "yuvj420p" }
          ],
          "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2" }
        }
        """;

        var result = MediaProbeService.Parse(json, ".heic");

        Assert.Equal(1, result.TileGridStreamGroupIndex);
        Assert.Equal(4284, result.Width);
        Assert.Equal(5712, result.Height);
        Assert.Equal("yuvj420p", result.PixelFormat);
    }

    [Fact]
    public void Parse_swaps_still_jpeg_dimensions_when_frame_display_matrix_is_quarter_turn()
    {
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "mjpeg", "width": 3840, "height": 2160, "pix_fmt": "yuvj420p" }
          ],
          "frames": [
            {
              "side_data_list": [
                { "side_data_type": "3x3 displaymatrix", "rotation": -90 }
              ]
            }
          ],
          "format": { "format_name": "image2" }
        }
        """;

        var result = MediaProbeService.Parse(json, ".jpg");

        Assert.Equal(MediaKind.Image, result.MediaKind);
        Assert.Null(result.TileGridStreamGroupIndex);
        Assert.True(result.DisplayMatrixSeen);
        Assert.Equal(2160, result.Width);
        Assert.Equal(3840, result.Height);
    }

    [Fact]
    public void Parse_leaves_video_coded_dimensions_unchanged_for_rotated_video()
    {
        const string json = """
        {
          "streams": [
            {
              "index": 0,
              "codec_type": "video",
              "codec_name": "hevc",
              "width": 1920,
              "height": 1080,
              "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": -90 } ]
            }
          ],
          "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2" }
        }
        """;

        var result = MediaProbeService.Parse(json, ".mov");

        Assert.Equal(MediaKind.Video, result.MediaKind);
        Assert.Equal(1920, result.Width);
        Assert.Equal(1080, result.Height);
    }

    [Theory]
    [InlineData(-90, true)]
    [InlineData(90, true)]
    [InlineData(270, true)]
    [InlineData(-270, true)]
    [InlineData(0, false)]
    [InlineData(180, false)]
    [InlineData(-180, false)]
    public void Quarter_turn_rotation_classification_matches_axis_swap(double degrees, bool swapsAxes)
    {
        Assert.Equal(swapsAxes, MediaProbeService.IsQuarterTurnRotation(degrees));
    }

    [Fact]
    public void FfmpegCommandBuilder_routes_tiled_heic_through_filter_complex_stream_group()
    {
        var spec = new TranscodeSpec(
            "/data/photos/IMG_0091.heic",
            "/work/IMG_0091.webp",
            VideoCodec: null,
            Crf: null,
            Preset: null,
            TonemapToSdr: false,
            Kind: MediaKind.Image,
            ImageEncoder: "libwebp",
            ImageQuality: 82)
        {
            ImageTileGridGroupIndex = 0
        };

        var args = FfmpegCommandBuilder.Build(spec, 0);

        Assert.DoesNotContain("0:v:0", args);
        Assert.DoesNotContain("-vf", args);
        Assert.Equal("[0:g:0]null[outv]", ValueAfter(args, "-filter_complex"));
        Assert.Equal("[outv]", ValueAfter(args, "-map"));
    }

    [Fact]
    public void FfmpegCommandBuilder_chains_downscale_inside_filter_complex_for_tiled_heic()
    {
        var scale = ImageScale.BuildFilter(ImageDownscaleMode.MaxLongEdge, 1920);
        var spec = new TranscodeSpec(
            "/data/photos/IMG_0089.heic",
            "/work/IMG_0089.webp",
            VideoCodec: null,
            Crf: null,
            Preset: null,
            TonemapToSdr: false,
            Kind: MediaKind.Image,
            ImageEncoder: "libwebp",
            ImageQuality: 82,
            ImageScaleFilter: scale)
        {
            ImageTileGridGroupIndex = 0
        };

        var args = FfmpegCommandBuilder.Build(spec, 0);

        Assert.DoesNotContain("-vf", args);
        Assert.Equal($"[0:g:0]{scale}[outv]", ValueAfter(args, "-filter_complex"));
        Assert.Equal("[outv]", ValueAfter(args, "-map"));
    }

    [Fact]
    public void ImageQualityCommandBuilder_compares_against_tile_grid_group_when_present()
    {
        var command = ImageQualityCommandBuilder.Build(
            "/work/IMG_0089.webp",
            "/data/photos/IMG_0089.heic",
            "/tmp/ssim.log",
            new ImageQualityMeasurementContext(3024, 4032, ReferenceMayHaveAlpha: false, ReferenceTileGridGroupIndex: 0));

        Assert.Contains("[0:v]settb=AVTB,setpts=PTS-STARTPTS,scale=3024:4032:", command.FilterGraph);
        Assert.Contains("[1:g:0]settb=AVTB,setpts=PTS-STARTPTS,scale=3024:4032:", command.FilterGraph);
        Assert.DoesNotContain("[1:v]", command.FilterGraph);
    }

    [Fact]
    public void ImageComparisonReferenceService_uses_tile_grid_group_when_present()
    {
        var args = ImageComparisonReferenceService.BuildArguments(
            "/data/photos/IMG_0091.heic",
            "/work/ref.png",
            tileGridGroupIndex: 0);

        Assert.DoesNotContain("0:v:0", args);
        Assert.Equal("[0:g:0]null[outv]", ValueAfter(args, "-filter_complex"));
        Assert.Equal("[outv]", ValueAfter(args, "-map"));
    }

    [Fact]
    public void MediaThumbnail_uses_filter_complex_for_tiled_heic_thumbnails()
    {
        var args = MediaThumbnail.ImageThumbnailArguments("/data/photos/IMG_0089.heic", 240, tileGridGroupIndex: 0);

        Assert.DoesNotContain("-vf", args);
        Assert.Equal("[0:g:0]scale=-2:240[outv]", ValueAfter(args, "-filter_complex"));
        Assert.Equal("[outv]", ValueAfter(args, "-map"));
    }

    [Fact]
    public void Verification_blocks_single_tile_crop_once_true_grid_dimensions_are_probed()
    {
        var input = new VerificationInput(
            DecodeSucceeded: true,
            DecodeError: null,
            DecodeErrorCount: 0,
            OutputProbeSucceeded: true,
            OutputProbeError: null,
            OutputVideoCodec: "webp",
            OriginalSizeBytes: 2_320_000,
            OutputSizeBytes: 26_000,
            OriginalDurationSeconds: null,
            OutputDurationSeconds: null,
            OriginalAudioTrackCount: 0,
            OutputAudioTrackCount: 0,
            OriginalSubtitleTrackCount: 0,
            OutputSubtitleTrackCount: 0,
            OriginalIsHdr: false,
            OutputIsHdr: false,
            HdrConvertedToSdr: false,
            OriginalMaxAudioChannels: 0,
            OutputMaxAudioChannels: 0,
            OriginalMaxAudioSampleRate: 0,
            OutputMaxAudioSampleRate: 0,
            Kind: MediaKind.Image,
            OriginalWidth: 4032,
            OriginalHeight: 3024,
            OutputWidth: 512,
            OutputHeight: 512,
            ExpectedVideoCodec: "webp",
            ImageQualityMeasured: true,
            ImageSsim: 0.96,
            ImageMetadataMeasured: true,
            OriginalHasExif: true,
            OutputHasExif: true);

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        var dimensions = Assert.Single(report.Checks, c => c.Name == "Dimensions");
        Assert.Equal(CheckOutcome.Failed, dimensions.Outcome);
        Assert.Contains("4032x3024", dimensions.Detail);
        Assert.Contains("512x512", dimensions.Detail);
    }

    [Fact]
    public void Verification_passes_exif_rotated_portrait_jpeg_with_display_dimensions()
    {
        var input = new VerificationInput(
            DecodeSucceeded: true,
            DecodeError: null,
            DecodeErrorCount: 0,
            OutputProbeSucceeded: true,
            OutputProbeError: null,
            OutputVideoCodec: "webp",
            OriginalSizeBytes: 2_574_023,
            OutputSizeBytes: 420_000,
            OriginalDurationSeconds: null,
            OutputDurationSeconds: null,
            OriginalAudioTrackCount: 0,
            OutputAudioTrackCount: 0,
            OriginalSubtitleTrackCount: 0,
            OutputSubtitleTrackCount: 0,
            OriginalIsHdr: false,
            OutputIsHdr: false,
            HdrConvertedToSdr: false,
            OriginalMaxAudioChannels: 0,
            OutputMaxAudioChannels: 0,
            OriginalMaxAudioSampleRate: 0,
            OutputMaxAudioSampleRate: 0,
            Kind: MediaKind.Image,
            OriginalWidth: 2160,
            OriginalHeight: 3840,
            OutputWidth: 2160,
            OutputHeight: 3840,
            ExpectedVideoCodec: "webp",
            ImageQualityMeasured: true,
            ImageSsim: 0.953,
            ImageMetadataMeasured: true,
            OriginalHasExif: true,
            OutputHasExif: true);

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        var dimensions = Assert.Single(report.Checks, c => c.Name == "Dimensions");
        Assert.Equal(CheckOutcome.Passed, dimensions.Outcome);
    }

    [Fact]
    public async Task Real_exif_rotated_jpeg_probes_encodes_and_passes_ssim_and_dimensions()
    {
        if (!ToolAvailable("ffmpeg") || !ToolAvailable("ffprobe"))
        {
            return;
        }

        var dir = Directory.CreateTempSubdirectory("optimisarr-exif-orient-test-");
        try
        {
            var (encoder, extension, expectedCodec) = SelectImageEncoder();
            var rawJpg = Path.Combine(dir.FullName, "raw.jpg");
            var rotatedJpg = Path.Combine(dir.FullName, "rotated.jpg");
            var outputImage = Path.Combine(dir.FullName, "rotated" + extension);

            // Create a landscape 320x180 JPEG, then inject a valid EXIF APP1 Orientation=6 (Rotate 90 CW)
            // segment so its true display geometry is portrait 180x320.
            var gen = RunProcessWithOutput("ffmpeg", ["-nostdin", "-hide_banner", "-v", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=320x180:duration=1:rate=1",
                "-frames:v", "1", "-q:v", "3", rawJpg]);
            Assert.True(gen.ExitCode == 0, gen.Stderr);

            InjectExifOrientation6(rawJpg, rotatedJpg);

            var probeService = new MediaProbeService("ffprobe");
            var originalProbe = await probeService.ProbeAsync(rotatedJpg, CancellationToken.None);

            Assert.True(originalProbe.Success, originalProbe.Error);
            Assert.Equal(MediaKind.Image, originalProbe.MediaKind);
            Assert.True(originalProbe.DisplayMatrixSeen);
            Assert.Equal(180, originalProbe.Width);
            Assert.Equal(320, originalProbe.Height);

            var spec = new TranscodeSpec(
                rotatedJpg,
                outputImage,
                VideoCodec: null,
                Crf: null,
                Preset: null,
                TonemapToSdr: false,
                Kind: MediaKind.Image,
                ImageEncoder: encoder,
                ImageQuality: 85);
            var encodeArgs = FfmpegCommandBuilder.Build(spec, 0);
            var encodeResult = RunProcessWithOutput("ffmpeg", encodeArgs);
            Assert.True(encodeResult.ExitCode == 0, $"ffmpeg exited {encodeResult.ExitCode}: {encodeResult.Stderr}");

            var outputProbe = await probeService.ProbeAsync(outputImage, CancellationToken.None);
            Assert.True(outputProbe.Success, outputProbe.Error);
            Assert.Equal(180, outputProbe.Width);
            Assert.Equal(320, outputProbe.Height);

            var ssim = await new ImageQualityService("ffmpeg").MeasureAsync(
                rotatedJpg,
                outputImage,
                new ImageQualityMeasurementContext(originalProbe.Width!.Value, originalProbe.Height!.Value, false),
                CancellationToken.None);
            Assert.True(ssim.Measured, ssim.Error);
            Assert.True(ssim.Ssim >= 0.92, $"Expected SSIM >= 0.92, got {ssim.Ssim}");

            var report = VerificationEvaluator.Evaluate(
                new VerificationInput(
                    DecodeSucceeded: true,
                    DecodeError: null,
                    DecodeErrorCount: 0,
                    OutputProbeSucceeded: true,
                    OutputProbeError: null,
                    OutputVideoCodec: outputProbe.VideoCodec,
                    OriginalSizeBytes: new FileInfo(rotatedJpg).Length,
                    OutputSizeBytes: new FileInfo(outputImage).Length,
                    OriginalDurationSeconds: null,
                    OutputDurationSeconds: null,
                    OriginalAudioTrackCount: 0,
                    OutputAudioTrackCount: 0,
                    OriginalSubtitleTrackCount: 0,
                    OutputSubtitleTrackCount: 0,
                    OriginalIsHdr: false,
                    OutputIsHdr: false,
                    HdrConvertedToSdr: false,
                    OriginalMaxAudioChannels: 0,
                    OutputMaxAudioChannels: 0,
                    OriginalMaxAudioSampleRate: 0,
                    OutputMaxAudioSampleRate: 0,
                    Kind: MediaKind.Image,
                    OriginalWidth: originalProbe.Width,
                    OriginalHeight: originalProbe.Height,
                    OutputWidth: outputProbe.Width,
                    OutputHeight: outputProbe.Height,
                    ExpectedVideoCodec: expectedCodec,
                    ImageQualityMeasured: ssim.Measured,
                    ImageSsim: ssim.Ssim),
                VerificationPolicy.Default with { RequireSizeReduction = false, ImageMetadataGateEnabled = false });

            Assert.True(report.Passed, string.Join("; ", report.Checks.Where(c => c.Outcome == CheckOutcome.Failed).Select(c => $"{c.Name}: {c.Detail}")));
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Real_tiled_heic_probes_full_dimensions_encodes_and_passes_ssim()
    {
        if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/sips") || !ToolAvailable("ffmpeg") || !ToolAvailable("ffprobe"))
        {
            return;
        }

        var dir = Directory.CreateTempSubdirectory("optimisarr-heic-grid-test-");
        try
        {
            var (encoder, extension, expectedCodec) = SelectImageEncoder();
            var srcPng = Path.Combine(dir.FullName, "source.png");
            var tiledHeic = Path.Combine(dir.FullName, "tiled.heic");
            var outputImage = Path.Combine(dir.FullName, "tiled" + extension);

            // 1200x900 forces macOS sips to emit a multi-tile HEIF Tile Grid (512x512 tiles).
            var gen = RunProcessWithOutput("ffmpeg", ["-nostdin", "-hide_banner", "-v", "error", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=1200x900:duration=1:rate=1",
                "-frames:v", "1", srcPng]);
            Assert.True(gen.ExitCode == 0, gen.Stderr);
            var sips = RunProcessWithOutput("/usr/bin/sips", ["-s", "format", "heic", srcPng, "--out", tiledHeic]);
            Assert.True(sips.ExitCode == 0, sips.Stderr);

            var probeService = new MediaProbeService("ffprobe");
            var originalProbe = await probeService.ProbeAsync(tiledHeic, CancellationToken.None);

            Assert.True(originalProbe.Success, originalProbe.Error);
            Assert.Equal(MediaKind.Image, originalProbe.MediaKind);
            Assert.NotNull(originalProbe.TileGridStreamGroupIndex);
            Assert.Equal(1200, originalProbe.Width);
            Assert.Equal(900, originalProbe.Height);

            var spec = new TranscodeSpec(
                tiledHeic,
                outputImage,
                VideoCodec: null,
                Crf: null,
                Preset: null,
                TonemapToSdr: false,
                Kind: MediaKind.Image,
                ImageEncoder: encoder,
                ImageQuality: 85)
            {
                ImageTileGridGroupIndex = originalProbe.TileGridStreamGroupIndex
            };
            var encodeArgs = FfmpegCommandBuilder.Build(spec, 0);
            var encodeResult = RunProcessWithOutput("ffmpeg", encodeArgs);
            Assert.True(encodeResult.ExitCode == 0, $"ffmpeg exited {encodeResult.ExitCode}: {encodeResult.Stderr}");

            var outputProbe = await probeService.ProbeAsync(outputImage, CancellationToken.None);
            Assert.True(outputProbe.Success, outputProbe.Error);
            Assert.Equal(1200, outputProbe.Width);
            Assert.Equal(900, outputProbe.Height);

            var ssim = await new ImageQualityService("ffmpeg").MeasureAsync(
                tiledHeic,
                outputImage,
                new ImageQualityMeasurementContext(
                    originalProbe.Width!.Value,
                    originalProbe.Height!.Value,
                    false,
                    originalProbe.TileGridStreamGroupIndex),
                CancellationToken.None);
            Assert.True(ssim.Measured, ssim.Error);
            Assert.True(ssim.Ssim >= 0.92, $"Expected full-grid SSIM >= 0.92, got {ssim.Ssim}");

            var report = VerificationEvaluator.Evaluate(
                new VerificationInput(
                    DecodeSucceeded: true,
                    DecodeError: null,
                    DecodeErrorCount: 0,
                    OutputProbeSucceeded: true,
                    OutputProbeError: null,
                    OutputVideoCodec: outputProbe.VideoCodec,
                    OriginalSizeBytes: new FileInfo(tiledHeic).Length,
                    OutputSizeBytes: new FileInfo(outputImage).Length,
                    OriginalDurationSeconds: null,
                    OutputDurationSeconds: null,
                    OriginalAudioTrackCount: 0,
                    OutputAudioTrackCount: 0,
                    OriginalSubtitleTrackCount: 0,
                    OutputSubtitleTrackCount: 0,
                    OriginalIsHdr: false,
                    OutputIsHdr: false,
                    HdrConvertedToSdr: false,
                    OriginalMaxAudioChannels: 0,
                    OutputMaxAudioChannels: 0,
                    OriginalMaxAudioSampleRate: 0,
                    OutputMaxAudioSampleRate: 0,
                    Kind: MediaKind.Image,
                    OriginalWidth: originalProbe.Width,
                    OriginalHeight: originalProbe.Height,
                    OutputWidth: outputProbe.Width,
                    OutputHeight: outputProbe.Height,
                    ExpectedVideoCodec: expectedCodec,
                    ImageQualityMeasured: ssim.Measured,
                    ImageSsim: ssim.Ssim),
                VerificationPolicy.Default with { RequireSizeReduction = false, ImageMetadataGateEnabled = false });

            Assert.True(report.Passed, string.Join("; ", report.Checks.Where(c => c.Outcome == CheckOutcome.Failed).Select(c => $"{c.Name}: {c.Detail}")));
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    private static (string Encoder, string Extension, string ExpectedCodec) SelectImageEncoder()
    {
        var encoders = RunProcessWithOutput("ffmpeg", ["-hide_banner", "-encoders"]);
        return encoders.ExitCode == 0 && encoders.Stdout.Contains("libwebp", StringComparison.Ordinal)
            ? ("libwebp", ".webp", "webp")
            : ("mjpeg", ".jpg", "mjpeg");
    }

    private static void InjectExifOrientation6(string sourcePath, string destinationPath)
    {
        var jpeg = File.ReadAllBytes(sourcePath);
        Assert.True(jpeg.Length >= 2 && jpeg[0] == 0xFF && jpeg[1] == 0xD8);

        // Minimal big-endian TIFF inside JPEG APP1 ("Exif\0\0") with one IFD0 entry:
        // Tag 0x0112 (Orientation), Type 3 (SHORT), Count 1, Value 6 (Rotate 90 CW).
        byte[] app1 =
        [
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            (byte)'M', (byte)'M', 0x00, 0x2A,
            0x00, 0x00, 0x00, 0x08,
            0x00, 0x01,
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, 0x06, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        ];

        using var output = File.Create(destinationPath);
        output.Write(jpeg, 0, 2);
        output.Write(app1, 0, app1.Length);
        output.Write(jpeg, 2, jpeg.Length - 2);
    }

    private static bool ToolAvailable(string tool)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = tool,
                ArgumentList = { "-version" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null) return false;
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static int RunProcess(string tool, IReadOnlyList<string> arguments) =>
        RunProcessWithOutput(tool, arguments).ExitCode;

    private static (int ExitCode, string Stdout, string Stderr) RunProcessWithOutput(string tool, IReadOnlyList<string> arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = tool,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string ValueAfter(IReadOnlyList<string> args, string flag)
    {
        var index = args.ToList().IndexOf(flag);
        return index >= 0 && index + 1 < args.Count ? args[index + 1] : string.Empty;
    }
}
