namespace Optimisarr.Core.Verification;

/// <summary>Reads the one value ffprobe printed for a single selected stream.</summary>
/// <remarks>
/// FFmpeg 7 and 8 print a transport stream's (<c>.ts</c>, <c>.m2ts</c>) picture stream once for every
/// programme that holds it and once more for itself, with blank lines between. Every line is the same
/// value, so lines that disagree are no answer at all.
/// </remarks>
public static class SingleStreamValue
{
    public static string? Read(string probeOutput)
    {
        var values = probeOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.TrimEnd(','))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return values is [var value] ? value : null;
    }
}
