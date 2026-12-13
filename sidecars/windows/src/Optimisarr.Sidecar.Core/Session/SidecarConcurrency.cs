using System.Globalization;
using System.Text;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>Where the configured job concurrency came from.</summary>
public enum ConcurrencySource
{
    Default,
    OverrideFile,
    Environment,
}

/// <summary>
/// How many jobs this machine takes at once, where that choice came from, and any reason a
/// configured value fell back to one job.
/// </summary>
public sealed record ConcurrencyChoice(int Jobs, ConcurrencySource Source, string? Problem);

/// <summary>
/// How many jobs a Windows sidecar takes at once, from the administrator-controlled
/// <c>concurrency</c> override file or <c>OPTIMISARR_SIDECAR_CONCURRENCY</c>.
/// </summary>
public static class SidecarConcurrency
{
    public const string OverrideFileName = "concurrency";
    public const string Variable = "OPTIMISARR_SIDECAR_CONCURRENCY";
    public const int Maximum = 4;

    /// <summary>Longer than any sensible one-line number, short enough that reading it costs nothing.</summary>
    public const int MaximumOverrideFileBytes = 256;

    /// <summary>
    /// The override file first, then the environment variable, then one job. A present but unusable
    /// override file falls back to one job with the reason rather than silently reading the
    /// environment variable.
    /// </summary>
    public static ConcurrencyChoice Resolve(string? fromOverrideFile, string? fromEnvironment, string? overrideFileProblem = null)
    {
        if (overrideFileProblem is not null)
        {
            return new(1, ConcurrencySource.OverrideFile, overrideFileProblem);
        }

        if (!string.IsNullOrWhiteSpace(fromOverrideFile))
        {
            var (jobs, problem) = Parse(fromOverrideFile, "The concurrency file");
            return new(jobs, ConcurrencySource.OverrideFile, problem);
        }

        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            var (jobs, problem) = Parse(fromEnvironment, Variable);
            return new(jobs, ConcurrencySource.Environment, problem);
        }

        return new(1, ConcurrencySource.Default, null);
    }

    /// <summary>
    /// The configured number, or one with the reason when the setting cannot be used.
    ///
    /// <para>Anything unusable means one job, not the nearest allowed number. The Linux worker
    /// refuses to start on a bad value; a Windows service that refused would leave the machine
    /// silently offline until someone read the Event Log, so this one keeps working at the
    /// conservative default and says why. Rounding "8" down to four would hand the machine more
    /// simultaneous work than anyone actually chose.</para>
    /// </summary>
    public static (int Jobs, string? Problem) Parse(string? configured) => Parse(configured, Variable);

    public static (int Jobs, string? Problem) Parse(string? configured, string sourceName)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return (1, null);
        }

        return int.TryParse(configured.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var jobs)
            && jobs is >= 1 and <= Maximum
            ? (jobs, null)
            : (1, $"{sourceName} must be a whole number from 1 to {Maximum}; \"{configured}\" was ignored and one job at a time is used.");
    }

    /// <summary>
    /// What an ordinary user may never have done to the concurrency override file. It sets the
    /// machine's simultaneous job load, so it is trusted only when owned by, and changeable only by,
    /// SYSTEM, Administrators or TrustedInstaller.
    /// </summary>
    public static string? OverrideFileTrustProblem(string? ownerSid, IEnumerable<AccessEntry> access)
    {
        if (!WorkAccess.IsTrusted(ownerSid))
        {
            return $"The concurrency file is not owned by Administrators or SYSTEM, so it was not trusted and one job at a time is used. {FixAccess}";
        }

        return WorkAccess.UntrustedWriters(access).Count > 0
            ? $"The concurrency file can be changed by accounts other than Administrators and SYSTEM, so it was not trusted and one job at a time is used. {FixAccess}"
            : null;
    }

    /// <summary>
    /// The override file must be an ordinary file with one name: links and second hard links are
    /// refused rather than followed.
    /// </summary>
    public static string? OverrideFileShapeProblem(bool isLink, bool isDirectory, uint links)
    {
        if (isLink)
        {
            return "The concurrency file is a link, so it was not trusted and one job at a time is used. Replace it with an ordinary file.";
        }

        if (isDirectory)
        {
            return "The concurrency file is a folder, so one job at a time is used. Replace it with a file holding one number.";
        }

        return links == 1
            ? null
            : "The concurrency file has another name (a hard link) elsewhere on the drive, so it was not trusted and one job at a time is used. Delete it and create it again.";
    }

    /// <summary>The override file's bytes as one number. A BOM decides UTF-16 vs UTF-8.</summary>
    public static (string? Configured, string? Problem) ReadOverrideBytes(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return ReadOverrideText(reader.ReadToEnd());
    }

    /// <summary>The override file's text as one line, or why it cannot be used.</summary>
    public static (string? Configured, string? Problem) ReadOverrideText(string text)
    {
        var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        return lines.Length switch
        {
            0 => (null, null),
            1 => (lines[0], null),
            _ => (null, $"The concurrency file holds more than one line. It must hold a single whole number from 1 to {Maximum}; one job at a time is used."),
        };
    }

    private const string FixAccess =
        "From an administrator command prompt, run: icacls \"%ProgramData%\\Optimisarr\\Sidecar\\concurrency\" /inheritance:r /grant:r *S-1-5-18:F *S-1-5-32-544:F "
        + "then: icacls \"%ProgramData%\\Optimisarr\\Sidecar\\concurrency\" /setowner *S-1-5-32-544 and restart the service. "
        + "If the file still carries other accounts' access, delete it and create it again from the administrator prompt.";
}
