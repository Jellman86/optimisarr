using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

// A source NVDEC refuses is encoded again with software decoding.
public sealed class CudaDecodeFallbackTests
{
    private static readonly string[] Command =
    [
        "-y", "-progress", "pipe:1", "-nostats", "-hwaccel", "cuda", "-hwaccel_output_format", "cuda",
        "-fflags", "+genpts", "-i", "{{input}}", "-map", "0", "-c", "copy",
        "-filter:v:0", "scale_cuda=format=p010le", "-c:v:0", "av1_nvenc", "-rc", "vbr", "-cq", "32", "-b:v", "0",
        "-preset", "p7", "-c:a", "copy", "{{output}}.mkv",
    ];

    private const string NvdecRefusal =
        "[h264 @ 0x1] decoder->cvdl->cuvidCreateDecoder(&decoder->decoder, params) failed -> CUDA_ERROR_INVALID_VALUE: invalid argument\n" +
        "[h264 @ 0x1] Failed setup for format cuda: hwaccel initialisation returned error.\n" +
        "Impossible to convert between the formats supported by the filter 'graph -1 input from stream 0:0' and the filter 'auto_scale_0'";

    [Fact]
    public void A_refused_cuda_decode_becomes_the_same_command_decoded_in_software()
    {
        var fallback = CudaDecodeFallback.For(Command, NvdecRefusal);

        Assert.NotNull(fallback);
        Assert.DoesNotContain("-hwaccel", fallback!);
        Assert.DoesNotContain("-hwaccel_output_format", fallback);
        Assert.DoesNotContain("cuda", fallback);
        var filter = fallback.ToList().IndexOf("-filter:v:0");
        Assert.Equal("format=p010le", fallback[filter + 1]);
        Assert.Equal(Command.Length - 4, fallback.Count);
        Assert.Contains("av1_nvenc", fallback);
        // The worker's own command check accepts it, as the server writes this form itself.
        Assert.Null(AssignmentCommand.Refuse(Command, "mkv"));
        Assert.Null(AssignmentCommand.Refuse(fallback, "mkv"));
    }

    [Fact]
    public void Any_other_failure_is_not_retried()
    {
        Assert.Null(CudaDecodeFallback.For(Command, "Error while decoding stream #0:0: Invalid data found when processing input"));
        Assert.Null(CudaDecodeFallback.For(Command, null));
    }

    [Fact]
    public void A_command_without_cuda_decode_has_nothing_to_fall_back_from()
    {
        var software = Command.Where((_, index) => index is < 4 or > 7).ToArray();
        Assert.Null(CudaDecodeFallback.For(software, NvdecRefusal));
    }

    [Fact]
    public void A_chain_with_another_gpu_filter_has_no_software_form()
    {
        var scaled = Command.Select(argument => argument == "scale_cuda=format=p010le" ? "scale_cuda=1280:720:format=p010le" : argument).ToArray();
        Assert.Null(CudaDecodeFallback.For(scaled, NvdecRefusal));
    }
}
