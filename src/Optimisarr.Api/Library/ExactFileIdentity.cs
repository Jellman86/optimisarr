using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Optimisarr.Api.Library;

/// <summary>Only supported filesystem identities permit metadata-based hash reuse.</summary>
internal static class ExactFileIdentity
{
    /// <summary>
    /// Identity, size, change time and modification time captured in a single metadata call.
    /// </summary>
    internal readonly record struct Snapshot(
        string Identity,
        (long Seconds, long Nanoseconds) Change,
        (long Seconds, long Nanoseconds) Modified,
        long Size);

    /// <summary>
    /// Reads identity, size, change time and modification time atomically from one stat call, or
    /// null on platforms or filesystems where any required field is unavailable.
    /// </summary>
    public static Snapshot? ReadSnapshot(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                const uint mask = 0x40u | 0x80u | 0x100u | 0x200u; // STATX_MTIME | STATX_CTIME | STATX_INO | STATX_SIZE
                return Statx(-100, path, 0, mask, out var linux) == 0
                    && (linux.Mask & mask) == mask
                    && linux.Inode != 0
                    && linux.Size <= long.MaxValue
                    ? new Snapshot(
                        $"linux:{linux.DeviceMajor}:{linux.DeviceMinor}:{linux.Inode}",
                        (linux.ChangeSeconds, linux.ChangeNanoseconds),
                        (linux.ModifiedSeconds, linux.ModifiedNanoseconds),
                        (long)linux.Size)
                    : null;
            }
            if (OperatingSystem.IsMacOS())
            {
                return Stat(path, out var mac) == 0 && mac.Inode != 0 && mac.Size >= 0
                    ? new Snapshot(
                        $"darwin:{mac.Device}:{mac.Inode}",
                        (mac.ChangeSeconds, mac.ChangeNanoseconds),
                        (mac.ModifiedSeconds, mac.ModifiedNanoseconds),
                        mac.Size)
                    : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    public static string? Read(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return Statx(-100, path, 0, 0x100, out var linux) == 0 && (linux.Mask & 0x100) != 0 && linux.Inode != 0
                    ? $"linux:{linux.DeviceMajor}:{linux.DeviceMinor}:{linux.Inode}" : null;
            if (OperatingSystem.IsMacOS())
                return Stat(path, out var mac) == 0 && mac.Inode != 0 ? $"darwin:{mac.Device}:{mac.Inode}" : null;
            if (OperatingSystem.IsWindows())
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return GetFileInformationByHandle(handle, out var windows)
                    ? $"windows:{windows.VolumeSerial}:{windows.IndexHigh}:{windows.IndexLow}" : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    public static string? Read(SafeFileHandle handle)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 0x100, out var linux) == 0
                    && (linux.Mask & 0x100) != 0 && linux.Inode != 0
                    ? $"linux:{linux.DeviceMajor}:{linux.DeviceMinor}:{linux.Inode}" : null;
            if (OperatingSystem.IsMacOS())
                return Fstat(handle, out var mac) == 0 && mac.Inode != 0 ? $"darwin:{mac.Device}:{mac.Inode}" : null;
            if (OperatingSystem.IsWindows())
                return GetFileInformationByHandle(handle, out var windows)
                    ? $"windows:{windows.VolumeSerial}:{windows.IndexHigh}:{windows.IndexLow}" : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    /// <summary>
    /// When this file's data or metadata last changed, by the clock a writer cannot set back. A
    /// modification time can be restored after a write; this cannot. Null where it is unavailable.
    /// </summary>
    public static (long Seconds, long Nanoseconds)? ChangeStamp(SafeFileHandle handle)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 0x80, out var linux) == 0 && (linux.Mask & 0x80) != 0
                    ? (linux.ChangeSeconds, linux.ChangeNanoseconds) : null;
            if (OperatingSystem.IsMacOS())
                return Fstat(handle, out var mac) == 0 ? (mac.ChangeSeconds, mac.ChangeNanoseconds) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    /// <summary>The change stamp of the file now at this path; null when it cannot be read.</summary>
    public static (long Seconds, long Nanoseconds)? ChangeStamp(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ChangeStamp(handle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// When the content of the file at this path was last written, to the nanosecond. Unlike
    /// the change time a rename keeps it, so it can tell that a renamed file was not written. Null
    /// where it is unavailable.
    /// </summary>
    public static (long Seconds, long Nanoseconds)? ModifiedStamp(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return Statx(-100, path, 0, 0x40, out var linux) == 0 && (linux.Mask & 0x40) != 0
                    ? (linux.ModifiedSeconds, linux.ModifiedNanoseconds) : null;
            if (OperatingSystem.IsMacOS())
                return Stat(path, out var mac) == 0 ? (mac.ModifiedSeconds, mac.ModifiedNanoseconds) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return null;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanoseconds;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedNanoseconds;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(48)] public long ModifiedSeconds;
        [FieldOffset(56)] public long ModifiedNanoseconds;
        [FieldOffset(64)] public long ChangeSeconds;
        [FieldOffset(72)] public long ChangeNanoseconds;
        [FieldOffset(96)] public long Size;
    }
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsFileInfo
    {
        [FieldOffset(28)] public uint VolumeSerial;
        [FieldOffset(44)] public uint IndexHigh;
        [FieldOffset(48)] public uint IndexLow;
    }
    [DllImport("libc", EntryPoint = "statx", CharSet = CharSet.Ansi)]
    private static extern int Statx(int directoryFd, string path, int flags, uint mask, out LinuxStat result);
    [DllImport("libc", EntryPoint = "stat", CharSet = CharSet.Ansi)]
    private static extern int Stat(string path, out DarwinStat result);
    [DllImport("libc", EntryPoint = "fstat")]
    private static extern int Fstat(SafeFileHandle handle, out DarwinStat result);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInfo result);
}
