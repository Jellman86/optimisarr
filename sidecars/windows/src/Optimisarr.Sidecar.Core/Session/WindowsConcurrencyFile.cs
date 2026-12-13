using System.Globalization;
using System.Runtime.Versioning;
using System.Text;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// Reads the concurrency override file, judging it on the one handle its text is read through,
/// using the same owner, access-list and link checks as <see cref="WindowsWorkLocationFile"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsConcurrencyFile
{
    public static (string? Configured, string? Problem) Read(string path) => Read(path, Thread.Sleep);

    /// <param name="wait">Waits between attempts while another program holds the file.</param>
    internal static (string? Configured, string? Problem) Read(string path, Action<TimeSpan> wait) =>
        WindowsProtectedOverrideFile.Read(
            path,
            wait,
            SidecarConcurrency.MaximumOverrideFileBytes,
            SidecarConcurrency.OverrideFileShapeProblem,
            SidecarConcurrency.OverrideFileTrustProblem,
            SidecarConcurrency.ReadOverrideBytes,
            sharingViolationMessage: "The concurrency file is held open by another program, so it could not be read and one job at a time is used. Close that program and restart the service.",
            tooLongMessage: "The concurrency file is far longer than one number, so it was not read and one job at a time is used.",
            readFailureMessage: detail => $"The concurrency file could not be read ({detail}), so one job at a time is used.");
}

/// <summary>
/// Writes administrator-controlled sidecar settings files under ProgramData without following
/// links and with SYSTEM + Administrators-only access from creation.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsSidecarSettingsFile
{
    private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static void WriteSettings(string directory, string workLocation, int concurrency)
    {
        var trimmedWork = workLocation.Trim();
        if (WorkLocation.PathProblem(trimmedWork) is { } pathProblem)
        {
            throw new ArgumentException(pathProblem, nameof(workLocation));
        }

        if (concurrency is < 1 or > SidecarConcurrency.Maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(concurrency),
                $"Jobs at once must be between 1 and {SidecarConcurrency.Maximum}.");
        }

        var normalizedWork = WorkLocation.Resolve(trimmedWork, null).Path
            ?? throw new ArgumentException("The work folder path could not be normalised.", nameof(workLocation));

        WriteLockedFile(directory, WorkLocation.OverrideFileName, normalizedWork);
        WriteLockedFile(directory, SidecarConcurrency.OverrideFileName, concurrency.ToString(CultureInfo.InvariantCulture));
    }

    internal static void WriteLockedFile(string directory, string fileName, string content)
    {
        Directory.CreateDirectory(directory);
        using var parent = WindowsFileApi.TryOpen(directory, WindowsFileApi.ListDirectory | WindowsFileApi.ReadAttributes,
            WindowsFileApi.ShareAll, out var openError);
        if (parent is null)
        {
            throw new IOException($"Could not open settings folder \"{directory}\" ({WindowsFileApi.Describe(openError)}).");
        }

        var parentId = WindowsFileApi.Identify(parent);
        if (parentId.IsLink || !parentId.IsDirectory)
        {
            throw new IOException($"Refusing to write settings into \"{directory}\" because it is not a real folder.");
        }

        // Refuse to follow or overwrite a symlink, junction or folder planted in place of the file.
        using (var existing = WindowsFileApi.OpenChild(parent, fileName, WindowsFileApi.ReadAttributes | WindowsFileApi.Delete, 0, out var existingError))
        {
            if (existing is not null)
            {
                var existingId = WindowsFileApi.Identify(existing);
                if (existingId.IsLink)
                {
                    throw new IOException($"Refusing to overwrite \"{fileName}\" because it is a link. Remove the link first.");
                }

                if (existingId.IsDirectory)
                {
                    throw new IOException($"Refusing to overwrite \"{fileName}\" because it is a folder.");
                }

                if (existingId.Links > 1)
                {
                    // Unlink the hard-linked entry before creating a clean file so another name cannot reach it.
                    WindowsFileApi.DeleteThroughHandle(existing);
                }
            }
            else if (!WindowsFileApi.IsMissing(existingError))
            {
                throw new IOException($"Could not inspect \"{fileName}\" ({WindowsFileApi.Describe(existingError)}).");
            }
        }

        var tempName = $".{fileName}.{Guid.NewGuid():N}.tmp";
        var tempPath = Path.Combine(directory, tempName);
        var targetPath = Path.Combine(directory, fileName);
        var bytes = Utf8WithoutBom.GetBytes(content + "\r\n");

        try
        {
            using (var created = WindowsFileApi.CreateAdministratorOnlyChildFile(
                       parent, tempName, WindowsFileApi.GenericWrite | WindowsFileApi.ReadControl | WindowsFileApi.WriteDac, 0, out var createError))
            {
                if (created is null)
                {
                    throw new IOException($"Could not create \"{fileName}\" ({WindowsFileApi.Describe(createError)}).");
                }

                using var stream = new FileStream(created, FileAccess.Write);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
