using System.Security.Cryptography;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Queue;

namespace Optimisarr.Tests;

// The original is read once to hash it; later checks trust only a file provably unchanged.
public sealed class ProvenHashesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "proven-" + Guid.NewGuid().ToString("N"));

    public ProvenHashesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        ProvenHashes.ForgetAll();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Original(string text = "original bytes")
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".mkv");
        File.WriteAllText(path, text);
        return path;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // The change time comes from statx; where the platform has none (Windows), there is never a proof
    // and every check reads the file, which is the safe side. These run in full on Linux, as in CI.
    private static bool Stamped(string path) => ProvenHashes.Read(path) is not null;

    [Fact]
    public async Task A_file_hashed_once_is_not_read_again_while_it_is_unchanged()
    {
        var path = Original();
        var hash = await ProvenHashes.HashAttemptAsync(path, "gone", CancellationToken.None);
        Assert.Equal(Sha(path), hash);
        if (!Stamped(path)) return;

        Assert.True(ProvenHashes.Holds(path, hash));
        Assert.True(await ProvenHashes.RequireMatchAsync(path, hash, "changed", CancellationToken.None));
    }

    [Fact]
    public async Task A_write_ends_the_proof()
    {
        var path = Original();
        var hash = await ProvenHashes.HashAttemptAsync(path, "gone", CancellationToken.None);
        if (!Stamped(path)) return;

        await Task.Delay(20);
        File.AppendAllText(path, "!");

        Assert.False(ProvenHashes.Holds(path, hash));
        await Assert.ThrowsAsync<AttemptContentChangedException>(() =>
            ProvenHashes.RequireMatchAsync(path, hash, "changed", CancellationToken.None));
    }

    [Fact]
    public async Task A_file_put_in_its_place_is_not_the_one_proven()
    {
        // What Sonarr or Radarr does on an upgrade: a new file moved over the old path.
        var path = Original("same size A");
        var hash = await ProvenHashes.HashAttemptAsync(path, "gone", CancellationToken.None);
        if (!Stamped(path)) return;

        var other = Original("same size B");
        File.Move(other, path, overwrite: true);

        Assert.False(ProvenHashes.Holds(path, hash));
        Assert.False(await ProvenHashes.MatchesAsync(path, hash, CancellationToken.None));
    }

    [Fact]
    public async Task Only_the_hash_that_was_proven_holds()
    {
        var path = Original();
        await ProvenHashes.HashAttemptAsync(path, "gone", CancellationToken.None);

        Assert.False(ProvenHashes.Holds(path, new string('a', 64)));
        Assert.False(ProvenHashes.Holds(path, null));
    }

    [Fact]
    public async Task A_proof_follows_its_file_through_a_rename_but_not_a_write_or_a_copy()
    {
        // Replacing renames the original into quarantine and the output into its place.
        var renamed = Original("renamed bytes");
        var written = Original("written bytes");
        var copied = Original("copied bytes");
        var hashes = new Dictionary<string, string>();
        foreach (var path in new[] { renamed, written, copied })
            hashes[path] = await ProvenHashes.HashAttemptAsync(path, "gone", CancellationToken.None);
        if (!Stamped(renamed)) return;
        await Task.Delay(2100);

        var proof = ProvenHashes.BeforeRename(renamed, hashes[renamed]);
        var quarantined = Path.Combine(_root, "trash", "renamed.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantined)!);
        File.Move(renamed, quarantined);
        Assert.True(ProvenHashes.AfterRename(proof, quarantined));
        Assert.True(ProvenHashes.Holds(quarantined, hashes[renamed]));
        Assert.True(await ProvenHashes.MatchesAsync(quarantined, hashes[renamed], CancellationToken.None));

        // Same size, same file, but written after the rename.
        proof = ProvenHashes.BeforeRename(written, hashes[written]);
        var placed = written + ".placed";
        File.Move(written, placed);
        await using (var stream = new FileStream(placed, FileMode.Open, FileAccess.Write))
            stream.Write("WRITTEN"u8);
        Assert.False(ProvenHashes.AfterRename(proof, placed));
        Assert.False(ProvenHashes.Holds(placed, hashes[written]));

        // A copy keeps size and modification time but is another file.
        proof = ProvenHashes.BeforeRename(copied, hashes[copied]);
        var copy = copied + ".copy";
        File.Copy(copied, copy);
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(copied));
        File.Delete(copied);
        Assert.False(ProvenHashes.AfterRename(proof, copy));

        // A proof of a file changed a moment ago is not carried: a write could share its clock tick.
        var fresh = Original("fresh bytes");
        var freshHash = await ProvenHashes.HashAttemptAsync(fresh, "gone", CancellationToken.None);
        Assert.Null(ProvenHashes.BeforeRename(fresh, freshHash));
        Assert.Null(ProvenHashes.BeforeRename(quarantined, new string('a', 64)));
    }
}
