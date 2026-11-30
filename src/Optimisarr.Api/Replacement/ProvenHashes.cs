using System.Collections.Concurrent;
using Optimisarr.Api.Library;

namespace Optimisarr.Api.Replacement;

/// <summary>
/// A file whose bytes were hashed, and proof that it is still the same file since.
///
/// <para>Judging and replacing a result can check the same file multiple times, each a full SHA-256
/// of 10–17 GB on a BluRay. A read that hashes the whole file records the file's identity (device
/// and inode), size and change time (ctime) from before and after the read; the proof stands only
/// when all three held still. A later check that finds the same three is the same bytes: every
/// write, truncation, rename-over or replacement changes the inode or the ctime, and the ctime is
/// kept by the kernel and cannot be set back by a program. Anything else, a missing stamp included,
/// reads the file in full as before.</para>
///
/// <para>Replacing renames both files (original into quarantine, output into its place), and a
/// rename changes the change time, so both used to be read in full again. A rename keeps the file
/// itself; <see cref="BeforeRename"/> and <see cref="AfterRename"/> carry the proof across when
/// identity, size and modification time all held.</para>
///
/// <para>Shared by the whole process; paths are the key, and only the latest proof per path is kept.</para>
/// </summary>
internal static class ProvenHashes
{
    internal readonly record struct Stamp(string Identity, (long Seconds, long Nanoseconds) Change, long Size);

    private sealed record Proof(Stamp Stamp, string Hash);

    private static readonly ConcurrentDictionary<string, Proof> Proofs = new(StringComparer.Ordinal);
    private const int MaximumProofs = 512;

    /// <summary>The identity, change time and size of the file at this path, or null when any is unavailable.</summary>
    public static Stamp? Read(string path)
    {
        try
        {
            var identity = ExactFileIdentity.Read(path);
            var change = ExactFileIdentity.ChangeStamp(path);
            var file = new FileInfo(path);
            return identity is not null && change is { } changed && file.Exists ? new Stamp(identity, changed, file.Length) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Remember that <paramref name="hash"/> is this file's content, if it held still from <paramref name="before"/> until now.</summary>
    public static void Record(string path, Stamp? before, string hash)
    {
        if (before is not { } stamp || !FileContentIdentity.IsHash(hash) || Read(path) != stamp) return;
        if (Proofs.Count >= MaximumProofs) Proofs.Clear();
        Proofs[Key(path)] = new Proof(stamp, hash.ToLowerInvariant());
    }

    /// <summary>True when the file at this path is, provably, still the one that hashed to <paramref name="hash"/>.</summary>
    public static bool Holds(string path, string? hash) =>
        FileContentIdentity.IsHash(hash)
        && Proofs.TryGetValue(Key(path), out var proof)
        && string.Equals(proof.Hash, hash, StringComparison.OrdinalIgnoreCase)
        && Read(path) == proof.Stamp;

    /// <summary>
    /// <see cref="FileContentIdentity.RequireMatchAsync"/>, without the read when a proof stands.
    /// True when the proof spared the read.
    /// </summary>
    public static async Task<bool> RequireMatchAsync(string path, string? expected, string detail, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Holds(path, expected)) return true;
        var before = Read(path);
        await FileContentIdentity.RequireMatchAsync(path, expected, detail, token);
        Record(path, before, expected!);
        return false;
    }

    /// <summary><see cref="FileContentIdentity.HashAttemptAsync"/>, recording the proof of what it read.</summary>
    public static async Task<string> HashAttemptAsync(string path, string detail, CancellationToken token)
    {
        var before = Read(path);
        var hash = await FileContentIdentity.HashAttemptAsync(path, detail, token);
        Record(path, before, hash);
        return hash;
    }

    /// <summary><see cref="FileContentIdentity.MatchesAsync"/>, without the read when a proof stands.</summary>
    public static async Task<bool> MatchesAsync(string path, string? expected, CancellationToken token)
    {
        if (Holds(path, expected)) return true;
        var before = Read(path);
        if (!await FileContentIdentity.MatchesAsync(path, expected, token)) return false;
        Record(path, before, expected!);
        return true;
    }

    /// <summary>A proof on its way to where its file is renamed.</summary>
    internal readonly record struct Carried(Stamp Stamp, (long Seconds, long Nanoseconds) Modified, string Hash);

    // A write lands in the clock tick of its moment. A change time this old means a write now carries
    // a modification time the proven one cannot have.
    private const long SettledSeconds = 2;

    /// <summary>
    /// Just before a rename, the standing proof that this file is <paramref name="hash"/>, with
    /// its modification time. Null without a standing proof, a modification time, or a change time that
    /// has settled; the file is then read in full after the rename, as before.
    /// </summary>
    public static Carried? BeforeRename(string path, string? hash)
    {
        if (!FileContentIdentity.IsHash(hash) || !Proofs.TryGetValue(Key(path), out var proof)
            || !string.Equals(proof.Hash, hash, StringComparison.OrdinalIgnoreCase)) return null;
        var modified = ExactFileIdentity.ModifiedStamp(path);
        if (modified is not { } written || Read(path) != proof.Stamp
            || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - proof.Stamp.Change.Seconds < SettledSeconds) return null;
        return new Carried(proof.Stamp, written, proof.Hash);
    }

    /// <summary>
    /// Just after the rename, the proof moves to <paramref name="destination"/> when the file
    /// there is the same file, unwritten: same identity (device and inode), size and modification time.
    /// A rename changes the change time, so that alone cannot carry it; a write sets the modification
    /// time to its moment. A copy (another disk) has another identity and is read in full as before.
    /// True when the proof moved.
    /// </summary>
    public static bool AfterRename(Carried? carried, string destination)
    {
        if (carried is not { } moved) return false;
        var stamp = Read(destination);
        if (stamp is not { } now || now.Identity != moved.Stamp.Identity || now.Size != moved.Stamp.Size
            || ExactFileIdentity.ModifiedStamp(destination) is not { } written || written != moved.Modified
            || Read(destination) != now) return false;
        if (Proofs.Count >= MaximumProofs) Proofs.Clear();
        Proofs[Key(destination)] = new Proof(now, moved.Hash);
        return true;
    }

    internal static void ForgetAll() => Proofs.Clear();

    private static string Key(string path) => Path.GetFullPath(path);
}
