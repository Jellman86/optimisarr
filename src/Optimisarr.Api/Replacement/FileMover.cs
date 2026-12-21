using System.Security.Cryptography;

namespace Optimisarr.Api.Replacement;

public sealed record FileMoveResult(bool CrossFilesystem);

/// <summary>
/// Moves a file safely between locations that may be on different mounts. An atomic
/// rename is tried first; when the destination is on another filesystem the rename
/// fails, so we fall back to copy-plus-verify-plus-delete: the source is only removed
/// once the copy exists and its <em>content</em> — not merely its length — matches a
/// SHA-256 digest of the source, so a partial or corrupted cross-device copy can never
/// stand in for the original. The destination is never overwritten — callers guarantee a
/// free destination, so an existing file means something is wrong and we refuse rather
/// than clobber data.
/// </summary>
public static class FileMover
{
    public static bool CanMoveAtomically(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);

        var probe = Guid.NewGuid().ToString("N");
        var source = Path.Combine(sourceDirectory, $".optimisarr-move-probe-{probe}.src.tmp");
        var destination = Path.Combine(destinationDirectory, $".optimisarr-move-probe-{probe}.dst.tmp");

        try
        {
            File.WriteAllBytes(source, Array.Empty<byte>());
            return RenameOnly.Rename(source, destination) == RenameOutcome.Renamed;
        }
        // A non-writable directory throws UnauthorizedAccessException (Linux: "Permission
        // denied"), which is not an IOException — catch it too so a permissions problem is
        // reported as "can't move" rather than crashing the request.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            TryDelete(source);
            TryDelete(destination);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover empty probe file is harmless.
        }
    }

    public static FileMoveResult Move(string source, string destination)
    {
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Source file does not exist.", source);
        }

        if (File.Exists(destination))
        {
            throw new IOException($"Destination already exists: {destination}");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        return RenameOnly.Rename(source, destination) switch
        {
            RenameOutcome.Renamed => new FileMoveResult(CrossFilesystem: false),
            RenameOutcome.DestinationExists => throw new IOException($"Destination already exists: {destination}"),
            _ => CopyVerifyDelete(source, destination),
        };
    }

    /// <summary>
    /// A copy proved identical to its source, which stays in place. Any partial or unproved copy is removed.
    /// </summary>
    internal static void CopyVerified(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
            throw new IOException($"Destination already exists: {destination}");
        try
        {
            File.Copy(source, destination, overwrite: false);
            VerifyCopiedContent(source, destination);
        }
        catch
        {
            TryDelete(destination);
            throw;
        }
    }

    /// <summary>The source is deleted only after the copy is proved identical to it.</summary>
    internal static FileMoveResult CopyVerifyDelete(string source, string destination, Action<string, string>? verify = null)
    {
        File.Copy(source, destination, overwrite: false);

        try
        {
            (verify ?? VerifyCopiedContent)(source, destination);
        }
        catch
        {
            // The copy is unverified, so it must not be left where it could be mistaken for the
            // original; remove it and let the caller's failure handling restore from quarantine.
            TryDelete(destination);
            throw;
        }

        File.Delete(source);
        return new FileMoveResult(CrossFilesystem: true);
    }

    /// <summary>
    /// Confirms a copy is a faithful, complete duplicate of its source: same length, then an
    /// identical SHA-256 digest. Length is the cheap pre-check that rejects a truncated copy
    /// immediately; the hash catches same-length corruption a length check would miss. Throws
    /// <see cref="IOException"/> on any mismatch.
    /// </summary>
    internal static void VerifyCopiedContent(string source, string destination)
    {
        var expectedLength = new FileInfo(source).Length;
        if (new FileInfo(destination).Length != expectedLength)
        {
            throw new IOException(
                $"Copy verification failed: {destination} size does not match the source.");
        }

        if (!Sha256(source).AsSpan().SequenceEqual(Sha256(destination)))
        {
            throw new IOException(
                $"Copy verification failed: {destination} content does not match the source.");
        }
    }

    private static byte[] Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
