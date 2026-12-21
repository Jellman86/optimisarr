using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Optimisarr.Core.Logging;

/// <summary>Reads and writes the one-object-per-line file format, and the plain text people copy.</summary>
public static class JobLogFormat
{
    private const int Version = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        // Titles stay readable in the file. Line breaks and control characters are still escaped,
        // so an entry is always one line, and the web app renders every value as text.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private sealed record Line(
        [property: JsonPropertyName("t")] DateTimeOffset? Time,
        [property: JsonPropertyName("a")] int Attempt,
        [property: JsonPropertyName("s")] string? Source,
        [property: JsonPropertyName("l")] JobLogLevel Level,
        [property: JsonPropertyName("k")] JobLogKind Kind,
        [property: JsonPropertyName("c")] string? Code,
        [property: JsonPropertyName("m")] string? Text,
        [property: JsonPropertyName("d")] IReadOnlyDictionary<string, string>? Values,
        [property: JsonPropertyName("w")] string? Lease,
        [property: JsonPropertyName("n")] long? Sequence);

    private sealed record HeaderLine(
        [property: JsonPropertyName("v")] int? Version,
        [property: JsonPropertyName("job")] int? Job,
        [property: JsonPropertyName("queued")] long? Queued);

    public static string Serialize(JobLogEntry entry) => JsonSerializer.Serialize(
        new Line(entry.Time.ToUniversalTime(), entry.Attempt, entry.Source, entry.Level, entry.Kind, entry.Code,
            entry.Text, entry.Values, entry.Lease, entry.Sequence), Options);

    public static bool TryParse(string line, out JobLogEntry? entry)
    {
        entry = null;
        if (Read<Line>(line) is not { Time: { } time, Source: { } source, Code: { } code, Text: { } text } read) return false;
        entry = new(time, read.Attempt, source, read.Level, read.Kind, code, text, read.Values, read.Lease, read.Sequence);
        return true;
    }

    public static string Header(int jobId, DateTimeOffset? enqueuedAt) =>
        JsonSerializer.Serialize(new HeaderLine(Version, jobId, enqueuedAt?.ToUnixTimeMilliseconds()), Options);

    public static bool TryParseHeader(string line, out JobLogHeader? header)
    {
        header = Read<HeaderLine>(line) is { Version: not null, Job: { } job } read ? new(job, read.Queued) : null;
        return header is not null;
    }

    /// <param name="attemptHeadings">Off for the server's own log, which has no attempts.</param>
    public static string ToText(IEnumerable<JobLogEntry> entries, bool attemptHeadings = true)
    {
        var text = new StringBuilder();
        int? attempt = null;
        foreach (var entry in entries)
        {
            if (attemptHeadings && entry.Attempt != attempt)
            {
                if (attempt is not null) text.Append('\n');
                attempt = entry.Attempt;
                text.Append(entry.Attempt == 0 ? "=== Queued ===\n" : $"=== Attempt {entry.Attempt} ===\n");
            }
            AppendText(text, entry);
        }
        return text.ToString();
    }

    private static void AppendText(StringBuilder text, JobLogEntry entry)
    {
        text.Append(entry.Time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("Z  ")
            .Append(entry.Level.ToString().ToUpperInvariant().PadRight(7)).Append(entry.Source).Append("  ");
        var lines = entry.Text.ReplaceLineEndings("\n").Split('\n');
        if (entry.Kind == JobLogKind.Output) text.Append("output\n");
        else
        {
            text.Append(lines[0]).Append('\n');
            lines = lines[1..];
        }
        foreach (var line in lines) text.Append("    ").Append(line).Append('\n');
    }

    private static T? Read<T>(string line) where T : class
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return null;
        try { return JsonSerializer.Deserialize<T>(line, Options); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
    }
}
