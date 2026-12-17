namespace Optimisarr.Core.Queue;

/// <summary>
/// How a job's owned scratch workspace is named and marked. The folder name carries the job and a
/// random nonce, and the marker file inside holds the same nonce, so a later pass can recognise
/// the job's own workspace without trusting any other folder in the work tree.
/// </summary>
public static class OwnedScratchNames
{
    public const string MarkerFileName = ".optimisarr-owner";
    public static IReadOnlyList<string> Purposes { get; } = ["adaptive-quality", "verification-reference"];

    public static string DirectoryName(string purpose, int jobId, string nonce) => $".{purpose}-{jobId}-{nonce}";

    /// <summary>The nonce when the folder name is one of this job's workspaces, otherwise null.</summary>
    public static string? NonceFor(string directoryName, int jobId) =>
        TryParse(directoryName, out var parsedJobId, out var nonce) && parsedJobId == jobId ? nonce : null;

    /// <summary>Parses a workspace folder name into its owning job ID and 32-hex nonce.</summary>
    public static bool TryParse(string directoryName, out int jobId, out string nonce)
    {
        foreach (var purpose in Purposes)
        {
            var prefix = $".{purpose}-";
            if (!directoryName.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = directoryName[prefix.Length..];
            var separator = rest.IndexOf('-');
            if (separator <= 0 || rest[0] is < '1' or > '9') continue;
            if (!int.TryParse(rest[..separator], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out jobId) || jobId <= 0) continue;
            var candidate = rest[(separator + 1)..];
            if (candidate.Length == 32 && candidate.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                nonce = candidate;
                return true;
            }
        }
        jobId = 0;
        nonce = string.Empty;
        return false;
    }
}
