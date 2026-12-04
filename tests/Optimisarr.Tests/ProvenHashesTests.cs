using System.Security.Cryptography;
using Optimisarr.Api.Replacement;

namespace Optimisarr.Tests;

// A file hashed once is not read again during replacement while its atomic metadata snapshot holds
// and its timestamps are settled; any write, copy, replacement, or unsettled stamp reads in full.
public sealed class ProvenHashesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "proven-" + Guid.NewGuid().ToString("N"));

    public ProvenHashesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Original(string text = "original bytes")
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".mkv");
        File.WriteAllText(path, text);
        return path;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // Metadata proofs require statx (Linux) or stat (macOS); Windows always re-hashes safely.
    private static bool Stamped(string path) => ProvenHashes.Read(path) is not null;

    private static DateTimeOffset SettledNowFor(string path)
    {
        var snap = ProvenHashes.Read(path);
        var basis = snap is { } s
            ? DateTimeOffset.FromUnixTimeSeconds(Math.Max(s.Change.Seconds, s.Modified.Seconds))
            : DateTimeOffset.UtcNow;
        return basis.AddSeconds(5);
    }

    [Fact]
    public async Task A_settled_file_hashed_once_holds_its_proof_while_unchanged()
    {
        var path = Original();
        var hash = Sha(path);
        if (!Stamped(path)) return;

        // Freshly created files (< 2s old) must not be cached until settled.
        var freshStamp = ProvenHashes.Read(path)!.Value;
        var freshTime = DateTimeOffset.FromUnixTimeSeconds(freshStamp.Change.Seconds)
            .AddTicks(freshStamp.Change.Nanoseconds / 100);
        Assert.True(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None, now: freshTime.AddMilliseconds(500)));
        Assert.False(ProvenHashes.Holds(path, hash));

        // Once settled, MatchesAsync records the proof and subsequent checks hold.
        Assert.True(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None, now: SettledNowFor(path)));
        Assert.True(ProvenHashes.Holds(path, hash));
    }

    [Fact]
    public async Task A_write_ends_the_proof()
    {
        var path = Original();
        var hash = Sha(path);
        if (!Stamped(path)) return;

        Assert.True(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None, now: SettledNowFor(path)));
        Assert.True(ProvenHashes.Holds(path, hash));

        await Task.Delay(20);
        File.AppendAllText(path, "!");

        Assert.False(ProvenHashes.Holds(path, hash));
        Assert.False(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None));
    }

    [Fact]
    public async Task A_file_put_in_its_place_is_not_the_one_proven()
    {
        // What Sonarr or Radarr does on an upgrade: a new file moved over the old path.
        var path = Original("same size A");
        var hash = Sha(path);
        if (!Stamped(path)) return;

        Assert.True(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None, now: SettledNowFor(path)));

        var other = Original("same size B");
        File.Move(other, path, overwrite: true);

        Assert.False(ProvenHashes.Holds(path, hash));
        Assert.False(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None));
    }

    [Fact]
    public async Task Only_the_hash_that_was_proven_holds()
    {
        var path = Original();
        var hash = Sha(path);
        if (!Stamped(path)) return;

        Assert.True(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None, now: SettledNowFor(path)));

        Assert.False(ProvenHashes.Holds(path, new string('a', 64)));
        Assert.False(ProvenHashes.Holds(path, null));
    }

    [Fact]
    public async Task A_settled_proof_carries_locally_across_rename_without_caching_an_unsettled_ctime()
    {
        var renamed = Original("renamed bytes");
        var written = Original("written bytes");
        var copied = Original("copied bytes");
        if (!Stamped(renamed)) return;

        var settledNow = SettledNowFor(copied);
        var hashes = new Dictionary<string, string>();
        foreach (var path in new[] { renamed, written, copied })
        {
            hashes[path] = Sha(path);
            Assert.True(await ProvenHashes.MatchesAsync(path, hashes[path], CancellationToken.None, now: settledNow));
        }

        var carry = ProvenHashes.BeforeRename(renamed, hashes[renamed], settledNow);
        Assert.NotNull(carry);
        var quarantined = Path.Combine(_root, "trash", "renamed.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantined)!);
        File.Move(renamed, quarantined);
        var localProof = ProvenHashes.AfterRename(carry, quarantined);
        Assert.NotNull(localProof);
        // The carried proof holds locally for this replacement, but is NOT inserted into the
        // global cache with an unsettled ctime.
        Assert.True(ProvenHashes.Holds(localProof, quarantined, hashes[renamed]));
        Assert.False(ProvenHashes.Holds(quarantined, hashes[renamed]));
        Assert.True(await ProvenHashes.MatchesAsync(quarantined, hashes[renamed], CancellationToken.None, localProof));

        // Same size, same inode, but modified after the rename: local carry fails.
        carry = ProvenHashes.BeforeRename(written, hashes[written], settledNow);
        var placed = written + ".placed";
        File.Move(written, placed);
        await Task.Delay(20);
        await using (var stream = new FileStream(placed, FileMode.Open, FileAccess.Write))
            stream.Write("WRITTEN"u8);
        Assert.Null(ProvenHashes.AfterRename(carry, placed));

        // A copy keeps size and modification time, but gets a new inode: local carry fails.
        carry = ProvenHashes.BeforeRename(copied, hashes[copied], settledNow);
        var copy = copied + ".copy";
        File.Copy(copied, copy);
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(copied));
        File.Delete(copied);
        Assert.Null(ProvenHashes.AfterRename(carry, copy));

        // An unsettled file (created at current clock) never caches or carries a proof.
        var fresh = Original("fresh bytes");
        var freshHash = Sha(fresh);
        var freshSnap = ProvenHashes.Read(fresh)!.Value;
        var freshNow = DateTimeOffset.FromUnixTimeSeconds(freshSnap.Change.Seconds)
            .AddTicks(freshSnap.Change.Nanoseconds / 100)
            .AddMilliseconds(500);
        Assert.True(await ProvenHashes.MatchesAsync(fresh, freshHash, CancellationToken.None, now: freshNow));
        Assert.Null(ProvenHashes.BeforeRename(fresh, freshHash, freshNow));
        Assert.Null(ProvenHashes.BeforeRename(quarantined, new string('a', 64), settledNow));
    }
}
