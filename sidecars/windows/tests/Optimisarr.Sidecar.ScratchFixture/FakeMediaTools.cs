using System.Globalization;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Sidecar.Core.Capabilities;

namespace Optimisarr.Sidecar.ScratchFixture;

/// <summary>
/// Stands in for FFmpeg and an upscaling engine as real processes on every platform. FFmpeg's part reads
/// the picture count and size from the "source" file, and the encoder writes how many pictures it was
/// given, or takes none at all if the source says <c>hold-encoder</c>. A <c>behaviour</c> file beside the engine's models makes the engine misbehave.
/// </summary>
internal static class FakeMediaTools
{
    public static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        string? After(string option) => Array.IndexOf(args, option) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
        if (After("-o") is { } output) return await UpscaleAsync(After("-i")!, output, After("-m")!, int.Parse(After("-s")!, CultureInfo.InvariantCulture), After("-g"), token);
        if (args.Contains("1:t?"))
        {
            await File.WriteAllTextAsync(args[^1], await File.ReadAllTextAsync(After("-i")!, token) + "+attachments", token);
            return 0;
        }
        return args[^1] == "-" ? await DecodeAsync(After("-i")!, token) : await EncodeAsync(args[Array.LastIndexOf(args, "-i") + 1], args[^1], token);
    }

    private static async Task<int> DecodeAsync(string source, CancellationToken token)
    {
        var parts = (await File.ReadAllTextAsync(source, token)).Split(' ');
        var numbers = parts.Take(3).Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        await using var stdout = Console.OpenStandardOutput();
        for (var picture = 0; picture < numbers[0]; picture++) await stdout.WriteAsync(ProbePicture.Gradient(numbers[1], numbers[2]), token);
        if (parts.Contains("hang")) await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return 0;
    }

    private static async Task<int> EncodeAsync(string source, string candidate, CancellationToken token)
    {
        if (source != "-" && (await File.ReadAllTextAsync(source, token)).Contains("hold-encoder")) await Task.Delay(Timeout.InfiniteTimeSpan, token);
        await using var stdin = Console.OpenStandardInput();
        var pictures = 0;
        PictureSize? size = null;
        while (await PngStreamReader.ReadNextAsync(stdin, token) is { } picture) { pictures++; size = PngStreamReader.Dimensions(picture); }
        await File.WriteAllTextAsync(candidate, $"{pictures} pictures at {size?.Width}x{size?.Height}", token);
        return 0;
    }

    private static async Task<int> UpscaleAsync(string input, string output, string models, int scale, string? gpu, CancellationToken token)
    {
        await Console.Error.WriteLineAsync("[0 Fixture GPU]  queueC=0[1]  queueG=0[1]");
        var note = Path.Combine(models, "behaviour");
        var behaviour = File.Exists(note) ? await File.ReadAllTextAsync(note, token) : "";
        if (behaviour == "crash") { await Console.Error.WriteLineAsync("vkQueueSubmit failed -4"); return 255; }
        if (behaviour == "hang")
        {
            // Renamed into place, because Windows refuses to share a file that is still being written.
            await File.WriteAllTextAsync(note + "-starting", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), token);
            File.Move(note + "-starting", note + "-started", overwrite: true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        foreach (var picture in Directory.GetFiles(input).Order(StringComparer.Ordinal).Skip(behaviour == "drop" ? 1 : 0))
        {
            var size = PngStreamReader.Dimensions(await File.ReadAllBytesAsync(picture, token));
            var factor = behaviour == "wrong-size" ? 1 : scale;
            await File.WriteAllBytesAsync(Path.Combine(output, Path.GetFileName(picture)), ProbePicture.Gradient(size.Width * factor, size.Height * factor), token);
        }
        return gpu is null or "0" ? 0 : 255;
    }
}
