using System.ComponentModel;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// Reads an administrator-controlled override file on Windows, judging it on the one handle its
/// text is read through.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProtectedOverrideFile
{
    private const int SharingAttempts = 5;
    private static readonly TimeSpan SharingRetryDelay = TimeSpan.FromMilliseconds(200);

    public static (string? Configured, string? Problem) Read(
        string path,
        Action<TimeSpan> wait,
        int maximumBytes,
        Func<bool, bool, uint, string?> shapeProblem,
        Func<string?, IEnumerable<AccessEntry>, string?> trustProblem,
        Func<byte[], (string? Configured, string? Problem)> parseBytes,
        string sharingViolationMessage,
        string tooLongMessage,
        Func<string, string> readFailureMessage)
    {
        SafeFileHandle? handle = null;
        var error = 0;
        for (var attempt = 1; attempt <= SharingAttempts; attempt++)
        {
            handle = WindowsFileApi.TryOpen(path, WindowsFileApi.GenericRead | WindowsFileApi.ReadControl, WindowsFileApi.ShareRead, out error);
            if (handle is not null || error != WindowsFileApi.ErrorSharingViolation) break;
            if (attempt < SharingAttempts) wait(SharingRetryDelay);
        }

        if (handle is null)
        {
            return WindowsFileApi.IsMissing(error) ? (null, null)
                : error == WindowsFileApi.ErrorSharingViolation
                    ? (null, sharingViolationMessage)
                    : (null, readFailureMessage(WindowsFileApi.Describe(error)));
        }

        using (handle)
        {
            try
            {
                var identity = WindowsFileApi.Identify(handle);
                if (shapeProblem(identity.IsLink, identity.IsDirectory, identity.Links) is { } shape)
                {
                    return (null, shape);
                }

                if (identity.Size > (ulong)maximumBytes)
                {
                    return (null, tooLongMessage);
                }

                var (owner, access) = WindowsFileApi.ReadAccess(handle);
                if (trustProblem(owner, access ?? [new AccessEntry(WorkAccess.Everyone, 0x1F01FF)]) is { } untrusted)
                {
                    return (null, untrusted);
                }

                using var stream = new FileStream(handle, FileAccess.Read);
                var bytes = new byte[identity.Size];
                stream.ReadExactly(bytes);
                return parseBytes(bytes);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
            {
                return (null, readFailureMessage(failure.Message));
            }
        }
    }
}

/// <summary>Reads the work-location override file, judging it on the one handle its text is read through.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsWorkLocationFile
{
    /// <summary>
    /// The override file's one line, or why it must not be used. Absent means not configured; any
    /// other failure is a problem, never a silent fall-through to the next setting.
    ///
    /// <para>One handle, opened without following a link and without sharing writes, carries every
    /// check and then the read: whether it is a link, how many names it has, its size, its owner and
    /// access, and finally its text. Nothing can be swapped in between, because nothing is looked up
    /// by name a second time.</para>
    /// </summary>
    public static (string? Configured, string? Problem) Read(string path) => Read(path, Thread.Sleep);

    /// <param name="wait">Waits between attempts while another program holds the file.</param>
    internal static (string? Configured, string? Problem) Read(string path, Action<TimeSpan> wait) =>
        WindowsProtectedOverrideFile.Read(
            path,
            wait,
            WorkLocation.MaximumOverrideFileBytes,
            WorkLocation.OverrideFileShapeProblem,
            WorkLocation.OverrideFileTrustProblem,
            WorkLocation.ReadOverrideBytes,
            sharingViolationMessage: "The work-location file is held open by another program, so it could not be read and no work is taken. Close that program and restart the service.",
            tooLongMessage: "The work-location file is far longer than one folder path, so it was not read.",
            readFailureMessage: detail => $"The work-location file could not be read ({detail}).");
}
