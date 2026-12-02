using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;

namespace Optimisarr.Api.Library;

/// <summary>
/// Reads a music file's tags from its bytes for <see cref="MusicTagReader"/>, which decides what they
/// say. Every failure to read is an unreadable result, never an exception, so a caller that needs
/// the tags proved refuses rather than proceeds.
/// </summary>
public class MusicTagService
{
    public virtual async Task<MusicTagRead> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // The reads are a few small, positioned ones, so they run off the caller's thread.
            return await Task.Run(() =>
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return MusicTagReader.Read(Path.GetExtension(path), new FileBytes(handle, cancellationToken));
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return MusicTagRead.Unreadable($"the file could not be read: {error.Message}");
        }
    }

    /// <summary>An MP4-family file's tag atoms, read natively; unreadable rather than an exception on any failure.</summary>
    public virtual async Task<Mp4TagRead> ReadMp4Async(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Mp4TagReader.Read(new FileBytes(handle, cancellationToken));
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Mp4TagRead.Unreadable($"the file could not be read: {error.Message}");
        }
    }

    /// <summary>
    /// Writes Optimisarr's marker, and the source's tags FFmpeg had no iTunes atom for, into the tag
    /// list of an M4A FFmpeg has just written (see <see cref="Mp4TagCarryOver"/>). Only the new file
    /// changes. Null when done, or why not; verification refuses the file if a tag is then missing.
    /// </summary>
    /// <param name="sourceTags">The source's tags as ffprobe reports them.</param>
    /// <param name="outputTags">The new file's tags as ffprobe reports them, before this adds any.</param>
    /// <param name="sourceLanguage">The language the source's own tags state, if any.</param>
    public virtual async Task<string?> CarryOverMp4TagsAsync(
        string sourcePath,
        string outputPath,
        IReadOnlyDictionary<string, string>? sourceTags,
        IReadOnlyDictionary<string, string>? outputTags,
        string? sourceLanguage,
        string marker,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var handle = File.OpenHandle(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var file = new FileBytes(handle, cancellationToken);
                var read = Mp4TagReader.Read(file);
                if (read.Tags is not { } output) return $"its tags could not be read: {read.Problem}";
                // The sample offsets in the movie box point before it, so it can grow in place only at the end.
                if (!output.MoovIsLast) return "its movie box is not at the end of the file";
                Mp4Tags? source = null;
                if (Mp4TagReader.IsMp4Family(sourcePath))
                {
                    using var sourceHandle = File.OpenHandle(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    source = Mp4TagReader.Read(new FileBytes(sourceHandle, cancellationToken)).Tags;
                }

                var items = Mp4TagCarryOver.Plan(output, source, sourceTags, outputTags, sourceLanguage, marker);
                var moov = file.Read(output.MoovOffset, (int)(file.Length - output.MoovOffset));
                var rewritten = Mp4TagWriter.ReplaceItems(moov, items, out var problem);
                if (rewritten is null) return problem;
                RandomAccess.Write(handle, rewritten, output.MoovOffset);
                RandomAccess.SetLength(handle, output.MoovOffset + rewritten.Length);
                return null;
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"the file could not be written: {error.Message}";
        }
    }

    /// <summary>An MP4-family video's tags, read natively; unreadable rather than an exception on any failure.</summary>
    public virtual async Task<Mp4MovieTagRead> ReadMovieTagsAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Mp4MovieTagReader.Read(new FileBytes(handle, cancellationToken));
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Mp4MovieTagRead.Unreadable($"the file could not be read: {error.Message}");
        }
    }

    /// <summary>
    /// Puts an MP4-family video's own tags and cover art, and Optimisarr's marker, into the MP4-family
    /// file FFmpeg has just written from it, in place of FFmpeg's tags (see <see cref="Mp4MovieTagCarryOver"/>).
    /// Only the new file changes, and only its movie box. Null when done, or why not.
    /// </summary>
    public virtual async Task<string?> CopyMovieTagsAsync(string sourcePath, string outputPath, string marker, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() =>
            {
                Mp4MovieTagRead sourceRead;
                using (var sourceHandle = File.OpenHandle(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    sourceRead = Mp4MovieTagReader.Read(new FileBytes(sourceHandle, cancellationToken));
                if (sourceRead.Tags is not { } source) return $"the original's tags could not be read: {sourceRead.Problem}";

                using var handle = File.OpenHandle(outputPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var file = new FileBytes(handle, cancellationToken);
                var read = Mp4MovieTagReader.Read(file);
                if (read.Tags is not { } output) return $"the new file's tags could not be read: {read.Problem}";
                // The sample offsets in the movie box point before it, so it can change size in place only at the end.
                if (!output.MoovIsLast) return "the new file's movie box is not at the end of the file";

                var items = Mp4MovieTagCarryOver.Plan(output, source, marker);
                var moov = file.Read(output.MoovOffset, (int)(file.Length - output.MoovOffset));
                var rebuilt = Mp4MovieTagWriter.Rebuild(moov, source.KeptBoxes, items, out var problem);
                if (rebuilt is null) return $"the new file's movie box could not be rebuilt: {problem}";
                RandomAccess.Write(handle, rebuilt, output.MoovOffset);
                RandomAccess.SetLength(handle, output.MoovOffset + rebuilt.Length);
                return null;
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"the file could not be written: {error.Message}";
        }
    }

    /// <summary>
    /// Puts a trimmed MP3's source's own ID3 tags, and Optimisarr's marker, around the untagged audio
    /// FFmpeg has just written (see <see cref="Id3TagSplice"/>). The source is only read; the new file
    /// is written beside the output and takes its place only once complete. Null when done, or why not,
    /// with the output left as it was.
    /// </summary>
    public virtual async Task<string?> SpliceId3TagsAsync(string sourcePath, string outputPath, string marker, CancellationToken cancellationToken)
    {
        var staged = outputPath + ".tagged";
        try
        {
            return await Task.Run(() =>
            {
                Id3SplicePlan plan;
                using (var source = File.OpenHandle(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    plan = Id3TagSplice.Plan(new FileBytes(source, cancellationToken), marker);
                if (plan.Splice is not { } splice) return plan.Problem;

                using (var output = File.OpenHandle(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    // Told to write none, FFmpeg wrote none; any it had would end up inside the source's tags.
                    if (MusicTagReader.Read(".mp3", new FileBytes(output, cancellationToken)).Tags is not { Id3Version: null, HasId3v1: false, Tags.Count: 0 })
                        return "the trimmed audio already has tags of its own";
                }

                // The work folder is the job's own, so a staged file a stopped run left behind is replaced.
                using (var target = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    target.Write(splice.Head);
                    using (var audio = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        audio.CopyTo(target);
                    target.Write(splice.Tail);
                    target.Flush(flushToDisk: true);
                }
                File.Move(staged, outputPath, overwrite: true);
                return null;
            }, cancellationToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"the file could not be written: {error.Message}";
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }

    private sealed class FileBytes(Microsoft.Win32.SafeHandles.SafeFileHandle handle, CancellationToken cancellationToken) : IMusicTagBytes
    {
        public long Length { get; } = RandomAccess.GetLength(handle);

        public byte[] Read(long offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset < 0 || offset >= Length || count <= 0) return [];
            var buffer = new byte[(int)Math.Min(count, Length - offset)];
            var filled = 0;
            while (filled < buffer.Length)
            {
                var read = RandomAccess.Read(handle, buffer.AsSpan(filled), offset + filled);
                if (read == 0) break;
                filled += read;
            }
            return filled == buffer.Length ? buffer : buffer[..filled];
        }
    }
}
