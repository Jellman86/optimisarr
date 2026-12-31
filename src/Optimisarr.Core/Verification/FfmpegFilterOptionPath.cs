using System.Text;

namespace Optimisarr.Core.Verification;

/// <summary>
/// Escapes a file path for use as an unquoted FFmpeg filter option value (such as
/// <c>libvmaf=…:log_path=…</c> or <c>ssim=stats_file=…</c>).
///
/// <para>FFmpeg parses a <c>-lavfi</c> description in two <c>av_get_token</c> passes:</para>
/// <list type="number">
/// <item><description>The filtergraph parser (<c>libavfilter/graphparser.c</c>) splits on
/// <c>,</c>, <c>;</c>, <c>[</c>, and <c>]</c>, interprets <c>\</c> escapes and <c>'</c> quotes,
/// and trims unescaped leading/trailing whitespace.</description></item>
/// <item><description>The filter option parser (<c>av_opt_set_from_string</c>) splits on
/// <c>:</c>, interprets <c>\</c> escapes and <c>'</c> quotes a second time, and trims unescaped
/// leading/trailing whitespace.</description></item>
/// </list>
///
/// <para>Proved by opening real <c>libvmaf</c> logs and <c>ssim</c> statistics with FFmpeg 8.0.3 (the
/// Mac bundle) and 9.1 (the server image's VMAF build), and repeated by
/// <c>FfmpegFilterOptionPathIntegrationTests</c>:</para>
/// <list type="bullet">
/// <item><description>Windows paths (<c>C:\…</c>, UNC <c>\\…</c>, or any path on Windows) replace
/// <c>\</c> with <c>/</c>, which FFmpeg accepts as a directory separator on Windows.</description></item>
/// <item><description>POSIX paths treat <c>\</c> as a literal filename character and escape it as
/// <c>\\\\</c> (pass 1 produces <c>\\</c>; pass 2 produces <c>\</c>).</description></item>
/// <item><description>Apostrophes (<c>'</c>) require three backslashes (<c>\\\'</c>): pass 1
/// unescapes <c>\\</c> to <c>\</c> and <c>\'</c> to <c>'</c> (yielding <c>\'</c>), and pass 2
/// unescapes <c>\'</c> to a literal <c>'</c>. Two backslashes (<c>\\'</c>) fail because pass 1
/// consumes the apostrophe as an opening quote.</description></item>
/// <item><description>Colons (<c>:</c>) require two backslashes (<c>\\:</c>): pass 1 produces
/// <c>\:</c>, and pass 2 produces a literal <c>:</c>.</description></item>
/// <item><description>Filtergraph delimiters (<c>,</c>, <c>;</c>, <c>[</c>, <c>]</c>) require one
/// backslash (<c>\,</c>, <c>\;</c>, <c>\[</c>, <c>\]</c>): pass 1 produces the literal character,
/// which is not a delimiter in pass 2.</description></item>
/// <item><description>Leading and trailing spaces, tabs and line breaks require three backslashes
/// (<c>\\\</c> + char) so neither pass trims them; interior spaces are preserved verbatim by
/// <c>av_get_token</c>.</description></item>
/// </list>
///
/// <para>Worker template placeholders such as <c>{{log}}</c> contain none of these special
/// characters and pass through unchanged.</para>
/// </summary>
public static class FfmpegFilterOptionPath
{
    // Exactly what av_get_token trims. Other Unicode spaces are ordinary characters to FFmpeg.
    private static readonly char[] TrimmedByFfmpeg = [' ', '\t', '\n', '\r'];

    public static string Escape(string path) => Escape(path, IsWindowsPath(path));

    internal static string Escape(string path, bool windowsPathSeparators)
    {
        ArgumentNullException.ThrowIfNull(path);

        var leadingWhitespaceEnd = path.Length - path.TrimStart(TrimmedByFfmpeg).Length;
        var trailingWhitespaceStart = path.TrimEnd(TrimmedByFfmpeg).Length;
        var result = new StringBuilder(path.Length + 8);
        for (var i = 0; i < path.Length; i++)
        {
            var ch = path[i];
            if (i < leadingWhitespaceEnd || i >= trailingWhitespaceStart)
            {
                result.Append(@"\\\").Append(ch);
                continue;
            }

            switch (ch)
            {
                case '\\':
                    result.Append(windowsPathSeparators ? "/" : @"\\\\");
                    break;
                case '\'':
                    result.Append(@"\\\'");
                    break;
                case ':':
                    result.Append(@"\\:");
                    break;
                case ',':
                case ';':
                case '[':
                case ']':
                    result.Append('\\').Append(ch);
                    break;
                default:
                    result.Append(ch);
                    break;
            }
        }

        return result.ToString();
    }

    private static bool IsWindowsPath(string path) =>
        OperatingSystem.IsWindows()
        || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
        || path.StartsWith(@"\\", StringComparison.Ordinal);
}
