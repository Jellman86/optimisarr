using System.Text.RegularExpressions;

namespace Optimisarr.Core.Logging;

/// <summary>
/// Replaces a job's own folders, file names and title, so a log can be shared without them. It can
/// only hide what it is told about: the screen asks people to read a log through before posting it.
/// </summary>
public sealed partial class LogNameHider
{
    // A bare word this short ("Up", "It") appears in ordinary text. Full paths are always hidden.
    private const int ShortestBareName = 4;

    private readonly (string Name, string Replacement)[] _names;

    public LogNameHider(IEnumerable<string?> names)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!.Trim()))
        {
            var parts = name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var isPath = parts.Length > 1 || name[0] is '/' or '\\';
            var extension = isPath ? MediaExtension(parts[^1]) : string.Empty;
            if (!isPath)
            {
                if (name.Length >= ShortestBareName) AddVariants(replacements, name, "[name]");
                continue;
            }
            AddVariants(replacements, name[..^extension.Length], extension.Length > 0 ? "[file]" : "[folder]");
            var file = parts[^1][..^extension.Length];
            if (extension.Length == 0) continue;
            if (file.Length >= ShortestBareName) AddVariants(replacements, file, "[file]");
            // The title folder the file sits in. Folders above it are only ever shown as part of a path.
            if (parts.Length > 2 && parts[^2].Length >= ShortestBareName) AddVariants(replacements, parts[^2], "[folder]");
            var folder = name[..^parts[^1].Length].TrimEnd('/', '\\');
            if (parts.Length > 1 && folder.Length > 1) AddVariants(replacements, folder, "[folder]");
        }
        _names = replacements.OrderByDescending(pair => pair.Key.Length).Select(pair => (pair.Key, pair.Value)).ToArray();
    }

    public JobLogEntry Hide(JobLogEntry entry) => entry with
    {
        Text = HideText(entry.Kind == JobLogKind.Output ? WithoutFileTags(entry.Text) : entry.Text),
        Values = entry.Values?.ToDictionary(pair => pair.Key, pair => HideText(pair.Value))
    };

    private static void AddVariants(Dictionary<string, string> replacements, string value, string replacement)
    {
        replacements.TryAdd(value, replacement);
        // Logged commands use POSIX single-quote escaping (' -> '\''), which breaks plain substring matching.
        if (value.Contains('\'')) replacements.TryAdd(value.Replace("'", "'\\''", StringComparison.Ordinal), replacement);
        // JSON output (such as ffprobe) escapes backslashes and double quotes.
        if (value.Contains('\\') || value.Contains('"'))
            replacements.TryAdd(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal), replacement);
    }

    private string HideText(string text)
    {
        foreach (var (name, replacement) in _names)
            text = text.Replace(name, replacement, StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static string WithoutFileTags(string text)
    {
        var kept = new List<string>();
        var droppingContinuation = false;
        foreach (var line in text.Split('\n'))
        {
            if (FileTag().IsMatch(line))
            {
                droppingContinuation = true;
                continue;
            }
            if (droppingContinuation && FileTagContinuation().IsMatch(line)) continue;
            droppingContinuation = false;
            if (JsonFileTag().IsMatch(line)) continue;
            kept.Add(InlineJsonFileTag().Replace(line, "$1\"[hidden]\""));
        }
        return string.Join('\n', kept);
    }

    private static string MediaExtension(string file)
    {
        var extension = Path.GetExtension(file);
        return extension.Length is > 1 and <= 6 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : string.Empty;
    }

    private const string TagNames = "title|artist|album|album_artist|composer|performer|comment|description|synopsis|show|episode_id|episode_sort|season_number|network|genre|date|copyright|publisher|lyrics[^:\"]*|handler_name|filename|grouping|director|actor|keywords|purl|location[^:\"]*";

    // FFmpeg prints a file's own tags as indented "name : value" lines, with multi-line values
    // continuing on indented ": value" lines. Technical ones such as ENCODER and DURATION stay.
    [GeneratedRegex(@"^\s+(" + TagNames + @")\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileTag();

    [GeneratedRegex(@"^\s+:", RegexOptions.CultureInvariant)]
    private static partial Regex FileTagContinuation();

    // ffprobe -print_format json prints tags and the source path as JSON properties.
    [GeneratedRegex(@"^\s*""(" + TagNames + @")""\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonFileTag();

    [GeneratedRegex(@"(""(?:" + TagNames + @")""\s*:\s*)""(?:\\.|[^""\\])*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineJsonFileTag();
}
