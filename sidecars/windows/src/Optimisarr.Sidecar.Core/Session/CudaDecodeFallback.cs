namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// NVDEC refuses some sources outright (cuvidCreateDecoder: invalid argument; seen on a
/// 720x576 H.264 Main DVD rip). FFmpeg then decodes in software, but the command still asks for
/// frames on the GPU (scale_cuda), so the encode stops at once with "Impossible to convert between
/// the formats" (exit -40). Such a job is encoded again once with software decoding: the same
/// command without the CUDA decode options and with the 10-bit conversion done in system memory,
/// as the server's own command builder writes it for a worker without hardware decode.
/// </summary>
public static class CudaDecodeFallback
{
    private const string GpuConversion = "scale_cuda=format=p010le";
    private const string SoftwareConversion = "format=p010le";

    /// <summary>The software-decode form of a failed CUDA-decode encode, or null when this failure is something else.</summary>
    public static IReadOnlyList<string>? For(IReadOnlyList<string> arguments, string? errorTail)
    {
        if (!UsesCudaDecode(arguments) || string.IsNullOrEmpty(errorTail)
            || !(errorTail.Contains("Failed setup for format cuda", StringComparison.Ordinal)
                 || errorTail.Contains("cuvidCreateDecoder", StringComparison.Ordinal)
                 || errorTail.Contains("hwaccel initialisation returned error", StringComparison.Ordinal)))
        {
            return null;
        }

        var result = new List<string>(arguments.Count);
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if ((argument == "-hwaccel" || argument == "-hwaccel_output_format")
                && index + 1 < arguments.Count && arguments[index + 1] == "cuda")
            {
                index++;
                continue;
            }

            if (index > 0 && arguments[index - 1].StartsWith("-filter", StringComparison.Ordinal) || index > 0 && arguments[index - 1] == "-vf")
            {
                argument = argument.Replace(GpuConversion, SoftwareConversion, StringComparison.Ordinal);
                // Any other GPU filter needs CUDA frames too; without them there is no software form.
                if (argument.Contains("_cuda", StringComparison.Ordinal) || argument.Contains("hwupload", StringComparison.Ordinal)) return null;
            }

            result.Add(argument);
        }

        return result;
    }

    private static bool UsesCudaDecode(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index + 1 < arguments.Count; index++)
        {
            if (arguments[index] == "-hwaccel" && arguments[index + 1] == "cuda") return true;
        }
        return false;
    }
}
