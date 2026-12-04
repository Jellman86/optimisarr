using System.Collections.Concurrent;
using Optimisarr.Api.Library;

namespace Optimisarr.Api.Replacement;

/// <summary>
/// A file whose bytes were hashed, and proof that it is still the same file since.
///
/// <para>A replacement can check the same file more than once, each a full SHA-256 of 10-17 GB on a
/// large video. A read that hashes the whole file captures an atomic metadata snapshot (device and
/// inode, size, change time, and modification time) before and after the read; the proof is cached
/// only when all fields held still and the change time is settled (older than <see cref="SettledAge"/>),
/// preventing a same-clock-tick write race. Anything else, a missing stamp included, reads the file
/// in full as before.</para>
///
/// <para>Replacing renames files (original into quarantine, output into its place), and a rename
/// advances the change time while preserving the inode, size, and modification time.
/// <see cref="BeforeRename"/> and <see cref="AfterRename"/> carry a settled proof across a rename
/// into a locally-scoped <see cref="LocalProof"/> without storing an unsettled change time in the
/// process-wide cache.</para>
/// </summary>
internal static class ProvenHashes
{
    private sealed record Proof(ExactFileIdentity.Snapshot Snapshot, string Hash);

    /// <summary>A proof on its way to where its file is renamed.</summary>
    internal readonly record struct Carried(ExactFileIdentity.Snapshot Snapshot, string Hash);

    /// <summary>
    /// A proof carried across one rename, scoped to the replacement operation that performed it.
    /// Because a rename sets <c>ctime</c> to the current tick, this proof is never stored in the
    /// process-wide cache; callers pass it explicitly to <see cref="MatchesAsync"/>.
    /// </summary>
    internal sealed record LocalProof(string Path, ExactFileIdentity.Snapshot Snapshot, string Hash);

    private static readonly ConcurrentDictionary<string, Proof> Proofs = new(StringComparer.Ordinal);
    private const int MaximumProofs = 512;

    // A write lands in the filesystem clock tick of its moment. Requiring the stamp to be older
    // than this ensures a concurrent write cannot share the recorded timestamp.
    internal static readonly TimeSpan SettledAge = TimeSpan.FromSeconds(2);

    /// <summary>The atomic metadata snapshot of the file at this path, or null when unavailable.</summary>
    public static ExactFileIdentity.Snapshot? Read(string path) => ExactFileIdentity.ReadSnapshot(path);

    /// <summary>
    /// Remember that <paramref name="hash"/> is this file's content if its snapshot held still from
    /// <paramref name="before"/> until now and its change time is settled.
    /// </summary>
    public static void Record(string path, ExactFileIdentity.Snapshot? before, string hash, DateTimeOffset? now = null)
    {
        if (before is not { } snapshot || !FileContentIdentity.IsHash(hash) || !IsSettled(snapshot.Change, now ?? DateTimeOffset.UtcNow))
            return;
        if (Read(path) != snapshot)
            return;
        if (Proofs.Count >= MaximumProofs)
            Proofs.Clear();
        Proofs[Key(path)] = new Proof(snapshot, hash.ToLowerInvariant());
    }

    /// <summary>True when the file at this path is provably still the settled file that hashed to <paramref name="hash"/>.</summary>
    public static bool Holds(string path, string? hash) =>
        FileContentIdentity.IsHash(hash)
        && Proofs.TryGetValue(Key(path), out var proof)
        && string.Equals(proof.Hash, hash, StringComparison.OrdinalIgnoreCase)
        && Read(path) == proof.Snapshot;

    /// <summary>True when a locally-carried post-rename proof still matches the file now at <paramref name="path"/>.</summary>
    public static bool Holds(LocalProof? local, string path, string? hash) =>
        local is not null
        && FileContentIdentity.IsHash(hash)
        && string.Equals(local.Path, Key(path), StringComparison.Ordinal)
        && string.Equals(local.Hash, hash, StringComparison.OrdinalIgnoreCase)
        && Read(path) == local.Snapshot;

    /// <summary><see cref="FileContentIdentity.MatchesAsync"/>, skipping the full read when a proof stands.</summary>
    public static async Task<bool> MatchesAsync(
        string path,
        string? expected,
        CancellationToken token,
        LocalProof? localProof = null,
        DateTimeOffset? now = null)
    {
        token.ThrowIfCancellationRequested();
        if (Holds(localProof, path, expected) || Holds(path, expected))
            return true;

        var before = Read(path);
        if (!await FileContentIdentity.MatchesAsync(path, expected, token))
            return false;
        Record(path, before, expected!, now);
        return true;
    }

    /// <summary>
    /// Just before a rename, captures the standing settled proof for <paramref name="path"/>.
    /// Returns null unless a standing proof exists and both change time and modification time are
    /// settled; the file is then read in full after the move, as before.
    /// </summary>
    public static Carried? BeforeRename(string path, string? hash, DateTimeOffset? now = null)
    {
        if (!FileContentIdentity.IsHash(hash)
            || !Proofs.TryGetValue(Key(path), out var proof)
            || !string.Equals(proof.Hash, hash, StringComparison.OrdinalIgnoreCase))
            return null;

        var reference = now ?? DateTimeOffset.UtcNow;
        if (!IsSettled(proof.Snapshot.Change, reference) || !IsSettled(proof.Snapshot.Modified, reference))
            return null;

        return Read(path) == proof.Snapshot ? new Carried(proof.Snapshot, proof.Hash) : null;
    }

    /// <summary>
    /// Just after a rename, returns a locally-scoped proof for <paramref name="destination"/> when
    /// the file there is the exact same inode, size, and modification time as before the rename.
    /// A cross-filesystem copy gets a new inode and returns null so the caller hashes it in full.
    /// </summary>
    public static LocalProof? AfterRename(Carried? carried, string destination)
    {
        if (carried is not { } moved)
            return null;

        var after = Read(destination);
        if (after is not { } now
            || now.Identity != moved.Snapshot.Identity
            || now.Size != moved.Snapshot.Size
            || now.Modified != moved.Snapshot.Modified)
            return null;

        return new LocalProof(Key(destination), now, moved.Hash);
    }

    private static bool IsSettled((long Seconds, long Nanoseconds) stamp, DateTimeOffset now)
    {
        var stampTime = DateTimeOffset.FromUnixTimeSeconds(stamp.Seconds).AddTicks(stamp.Nanoseconds / 100);
        return now - stampTime >= SettledAge;
    }

    private static string Key(string path) => Path.GetFullPath(path);
}
