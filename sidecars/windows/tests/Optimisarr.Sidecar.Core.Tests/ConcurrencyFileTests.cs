using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Optimisarr.Sidecar.Core.Session;
using Optimisarr.Sidecar.Service;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// How the service reads the concurrency override file on Windows and how the elevated tray writes
/// both administrator-controlled override files: links and user-writable files are refused, and a
/// freshly written pair of files is immediately trusted by the service's own readers.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ConcurrencyFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "optimisarr-concurrency-file", Guid.NewGuid().ToString("N"));

    public ConcurrencyFileTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        // Links first, as links: a recursive delete must never be what cleans up a junction.
        foreach (var entry in new DirectoryInfo(_root).EnumerateFileSystemInfos())
            if (entry.LinkTarget is not null) entry.Delete();
        Directory.Delete(_root, recursive: true);
    }

    private string FilePath => Path.Combine(_root, SidecarConcurrency.OverrideFileName);

    [WindowsFact]
    public void An_absent_file_means_not_configured()
    {
        Assert.Equal((null, null), Program.ReadConcurrencyOverrideFile(FilePath));
        Assert.Equal((null, null), Program.ReadConcurrencyOverrideFile(Path.Combine(_root, "missing", SidecarConcurrency.OverrideFileName)));
    }

    [WindowsFact]
    public void A_file_another_program_holds_open_is_retried_then_refused_rather_than_skipped()
    {
        File.WriteAllText(FilePath, "2");
        var waits = 0;

        (string? Configured, string? Problem) read;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            read = WindowsConcurrencyFile.Read(FilePath, _ => waits++);
        }

        Assert.Null(read.Configured);
        Assert.Contains("held open by another program", read.Problem);
        Assert.Equal(4, waits);
    }

    [WindowsFact]
    public void A_file_the_current_user_made_is_not_trusted_unless_administrators_own_it()
    {
        File.WriteAllText(FilePath, "3");

        var (configured, problem) = Program.ReadConcurrencyOverrideFile(FilePath);

        Assert.Null(configured);
        Assert.Contains("not trusted", problem);
    }

    [WindowsFact]
    public void A_file_far_longer_than_one_number_is_refused_before_its_access_is_judged()
    {
        File.WriteAllText(FilePath, new string('2', SidecarConcurrency.MaximumOverrideFileBytes + 1));

        var (configured, problem) = Program.ReadConcurrencyOverrideFile(FilePath);

        Assert.Null(configured);
        Assert.Contains("far longer", problem);
    }

    [WindowsFact]
    public void A_link_in_place_of_the_file_is_refused_without_being_followed()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        WindowsLinks.Junction(FilePath, target);

        var (configured, problem) = Program.ReadConcurrencyOverrideFile(FilePath);

        Assert.Null(configured);
        Assert.Contains("link", problem);
    }

    [WindowsFact]
    public void A_file_with_a_second_hard_link_is_refused()
    {
        var other = Path.Combine(_root, "other-name");
        File.WriteAllText(other, "4");
        WindowsLinks.HardLink(FilePath, other);

        var (configured, problem) = Program.ReadConcurrencyOverrideFile(FilePath);

        Assert.Null(configured);
        Assert.Contains("hard link", problem);
    }

    [WindowsFact]
    public void Writing_settings_refuses_invalid_inputs_and_refuses_a_link_in_place_of_a_file()
    {
        Assert.Throws<ArgumentException>(() => WindowsSidecarSettingsFile.WriteSettings(_root, @"D:\", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsSidecarSettingsFile.WriteSettings(_root, @"D:\OptimisarrWork", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsSidecarSettingsFile.WriteSettings(_root, @"D:\OptimisarrWork", 5));

        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        WindowsLinks.Junction(Path.Combine(_root, WorkLocation.OverrideFileName), target);

        var exception = Assert.Throws<IOException>(() => WindowsSidecarSettingsFile.WriteSettings(_root, @"D:\OptimisarrWork", 2));
        Assert.Contains("link", exception.Message);
    }

    [WindowsElevatedFact]
    public void A_file_only_administrators_and_system_control_is_read()
    {
        File.WriteAllText(FilePath, "\uFEFF3\r\n");
        LockToAdministrators(FilePath);

        Assert.Equal(("3", null), Program.ReadConcurrencyOverrideFile(FilePath));
    }

    [WindowsElevatedFact]
    public void A_trusted_file_saved_as_utf16_is_read()
    {
        File.WriteAllText(FilePath, "4\r\n", Encoding.Unicode);
        LockToAdministrators(FilePath);

        Assert.Equal(("4", null), Program.ReadConcurrencyOverrideFile(FilePath));
    }

    [WindowsElevatedFact]
    public void Writing_settings_locks_both_override_files_so_the_service_reads_them_back_as_trusted()
    {
        // Even if an attacker previously planted a hard-linked file, writing settings unlinks it
        // and replaces it with a fresh file owned by Administrators and writable only by SYSTEM and Administrators.
        var decoy = Path.Combine(_root, "decoy");
        File.WriteAllText(decoy, "1");
        WindowsLinks.HardLink(FilePath, decoy);

        WindowsSidecarSettingsFile.WriteSettings(_root, @"D:\OptimisarrWork\", 3);

        Assert.Equal((@"D:\OptimisarrWork", null), Program.ReadOverrideFile(Path.Combine(_root, WorkLocation.OverrideFileName)));
        Assert.Equal(("3", null), Program.ReadConcurrencyOverrideFile(FilePath));
        // The decoy link still holds its old content because the settings file was unlinked and replaced, not overwritten in place.
        Assert.Equal("1", File.ReadAllText(decoy));
    }

    private static void LockToAdministrators(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }
}
