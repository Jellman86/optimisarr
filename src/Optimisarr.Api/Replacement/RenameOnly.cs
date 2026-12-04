using System.ComponentModel;
using System.Runtime.InteropServices;
using Optimisarr.Api.Library;

namespace Optimisarr.Api.Replacement;

internal enum RenameOutcome { Renamed, DestinationExists, CrossDevice, Unsupported }

/// <summary>
/// A rename that can only ever be a rename. .NET's <see cref="File.Move(string, string)"/> quietly
/// copies and then deletes the source when the two paths are on different mounts or volumes, which
/// on Linux includes separate bind mounts of one filesystem, so a caller cannot tell a rename from
/// an unverified copy. This never copies and never overwrites: it renames (or links then unlinks on
/// Linux filesystems that reject <c>RENAME_NOREPLACE</c>), or says why it did not, leaving both
/// paths untouched on any non-exceptional outcome other than <see cref="RenameOutcome.Renamed"/>.
/// </summary>
internal static class RenameOnly
{
    private const int AtFdCwd = -100;
    private const uint RenameNoReplace = 1;
    private const uint RenameExcl = 4;
    private const int Eperm = 1, Eacces = 13, Eexist = 17, Exdev = 18, Einval = 22, Emlink = 31, Enosys = 38, EnotsupLinux = 95, EnotsupDarwin = 45;
    private const int WindowsAccessDenied = 5, WindowsNotSameDevice = 17, WindowsFileExists = 80, WindowsAlreadyExists = 183;

    /// <summary>The link/unlink syscalls behind <see cref="LinkThenUnlink"/>, injectable for tests.</summary>
    internal sealed record LinkOperations(
        Func<string, string, int> Link,
        Func<string, int> Unlink,
        Func<int> LastError,
        Func<string, string?>? ReadIdentity = null);

    internal static readonly LinkOperations LinuxLinks = new(
        (source, destination) => LinkFile(source, destination),
        path => UnlinkFile(path),
        Marshal.GetLastPInvokeError,
        ExactFileIdentity.Read);

    public static RenameOutcome Rename(string source, string destination)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return MoveFileEx(source, destination, 0) ? RenameOutcome.Renamed : InterpretWindows(Marshal.GetLastPInvokeError(), source);
            var renamed = OperatingSystem.IsMacOS()
                ? RenameX(source, destination, RenameExcl)
                : RenameAt2(AtFdCwd, source, AtFdCwd, destination, RenameNoReplace);
            if (renamed == 0) return RenameOutcome.Renamed;
            var outcome = Interpret(Marshal.GetLastPInvokeError(), source);
            // Filesystems such as Unraid user shares (shfs, FUSE) reject RENAME_NOREPLACE with
            // EINVAL even though hard links work, turning same-filesystem moves into full copies.
            // A hard link refuses to replace an existing destination (EEXIST), preserving the
            // no-replace contract without copying.
            return outcome == RenameOutcome.Unsupported && OperatingSystem.IsLinux()
                ? LinkThenUnlink(source, destination, LinuxLinks)
                : outcome;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return RenameOutcome.Unsupported;
        }
    }

    /// <summary>
    /// Moves a name by linking the destination and then unlinking the source. <c>link</c> fails with
    /// EEXIST instead of replacing, so an existing destination is never touched. If the source name
    /// cannot be removed, the new name is removed only while it still refers to the same inode; any
    /// cleanup failure is reported in the thrown exception. Both names point at the same data, so
    /// neither step can lose it.
    /// </summary>
    internal static RenameOutcome LinkThenUnlink(string source, string destination, LinkOperations operations)
    {
        if (operations.Link(source, destination) != 0)
        {
            var error = operations.LastError();
            return error switch
            {
                Eexist => RenameOutcome.DestinationExists,
                Exdev => RenameOutcome.CrossDevice,
                // No hard links on this filesystem, or the link limit is reached: both paths are
                // untouched and the caller falls back to its verified copy.
                Eperm or Emlink or Einval or Enosys or EnotsupLinux => RenameOutcome.Unsupported,
                Eacces => throw new UnauthorizedAccessException($"Permission denied moving {source}."),
                _ => throw new IOException($"Could not link {source}: {Marshal.GetPInvokeErrorMessage(error)}."),
            };
        }

        if (operations.Unlink(source) != 0)
        {
            var error = operations.LastError();
            var cleanupDetail = TryRollbackLinkedDestination(source, destination, operations);
            var suffix = cleanupDetail is null ? string.Empty : $" {cleanupDetail}";
            throw error is Eacces or Eperm
                ? new UnauthorizedAccessException($"Permission denied moving {source}.{suffix}")
                : new IOException($"Could not remove {source} after linking it: {Marshal.GetPInvokeErrorMessage(error)}.{suffix}");
        }

        return RenameOutcome.Renamed;
    }

    private static string? TryRollbackLinkedDestination(string source, string destination, LinkOperations operations)
    {
        if (operations.ReadIdentity is { } readIdentity)
        {
            var sourceId = readIdentity(source);
            var destinationId = readIdentity(destination);
            if (sourceId is null || destinationId is null || !string.Equals(sourceId, destinationId, StringComparison.Ordinal))
            {
                return $"The linked destination {destination} was left in place because its file identity could not be confirmed to match {source}.";
            }
        }

        if (operations.Unlink(destination) != 0)
        {
            var cleanupError = operations.LastError();
            return $"Also could not remove the linked destination {destination} (remains on disk): {Marshal.GetPInvokeErrorMessage(cleanupError)}.";
        }

        return null;
    }

    private static RenameOutcome Interpret(int error, string source) => error switch
    {
        Eexist => RenameOutcome.DestinationExists,
        Exdev => RenameOutcome.CrossDevice,
        // A filesystem or kernel without no-replace rename. On Linux, Rename() tries LinkThenUnlink
        // next; where hard links are also unsupported, callers fall back to a verified copy.
        Einval or Enosys or EnotsupLinux or EnotsupDarwin => RenameOutcome.Unsupported,
        Eacces or Eperm => throw new UnauthorizedAccessException($"Permission denied moving {source}."),
        _ => throw new IOException($"Could not rename {source}: {Marshal.GetPInvokeErrorMessage(error)}."),
    };

    private static RenameOutcome InterpretWindows(int error, string source) => error switch
    {
        WindowsFileExists or WindowsAlreadyExists => RenameOutcome.DestinationExists,
        WindowsNotSameDevice => RenameOutcome.CrossDevice,
        WindowsAccessDenied => throw new UnauthorizedAccessException($"Permission denied moving {source}."),
        _ => throw new IOException($"Could not rename {source}: {new Win32Exception(error).Message}."),
    };

    [DllImport("libc", EntryPoint = "renameat2", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int RenameAt2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);

    [DllImport("libc", EntryPoint = "renamex_np", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int RenameX(string oldPath, string newPath, uint flags);

    [DllImport("libc", EntryPoint = "link", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int LinkFile(string oldPath, string newPath);

    [DllImport("libc", EntryPoint = "unlink", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int UnlinkFile(string path);

    // Flags 0: no MOVEFILE_COPY_ALLOWED, so another volume is an error, and no replacing.
    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string source, string destination, uint flags);
}
