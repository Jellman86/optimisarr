using Optimisarr.Api.Replacement;

namespace Optimisarr.Tests;

/// <summary>
/// Filesystems such as Unraid user shares (shfs, FUSE) answer renameat2(RENAME_NOREPLACE) with
/// EINVAL, which turned same-filesystem moves into full copies. The Linux fallback links the
/// destination name (which can never replace an existing file) and then removes the source name.
/// </summary>
public sealed class RenameLinkFallbackTests
{
    // Linux errno values.
    private const int Eperm = 1, Eio = 5, Eacces = 13, Eexist = 17, Exdev = 18, Emlink = 31;

    private sealed class FakeLinks
    {
        public List<string> Calls { get; } = [];
        public int LinkResult { get; set; }
        public Queue<int> UnlinkResults { get; } = new();
        public Queue<int> Errors { get; } = new();
        public int Error { get; set; }
        public Func<string, string?>? ReadIdentity { get; set; }

        public RenameOnly.LinkOperations Operations => new(
            (source, destination) => { Calls.Add($"link {source} -> {destination}"); return LinkResult; },
            path => { Calls.Add($"unlink {path}"); return UnlinkResults.Count > 0 ? UnlinkResults.Dequeue() : 0; },
            () => Errors.Count > 0 ? Errors.Dequeue() : Error,
            ReadIdentity);
    }

    [Fact]
    public void Links_the_new_name_then_removes_the_old_one()
    {
        var links = new FakeLinks();

        var outcome = RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations);

        Assert.Equal(RenameOutcome.Renamed, outcome);
        Assert.Equal(new[] { "link /data/a.mkv -> /data/trash/a.mkv", "unlink /data/a.mkv" }, links.Calls);
    }

    [Fact]
    public void Never_replaces_an_existing_destination()
    {
        var links = new FakeLinks { LinkResult = -1, Error = Eexist };

        var outcome = RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations);

        Assert.Equal(RenameOutcome.DestinationExists, outcome);
        Assert.Single(links.Calls);
    }

    [Fact]
    public void Reports_a_cross_device_pair_so_the_caller_copies()
    {
        var links = new FakeLinks { LinkResult = -1, Error = Exdev };

        Assert.Equal(RenameOutcome.CrossDevice,
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/transcode/a.mkv", links.Operations));
        Assert.Single(links.Calls);
    }

    [Theory]
    [InlineData(Eperm)]
    [InlineData(Emlink)]
    public void A_filesystem_without_hard_links_leaves_both_paths_for_the_verified_copy(int error)
    {
        var links = new FakeLinks { LinkResult = -1, Error = error };

        Assert.Equal(RenameOutcome.Unsupported,
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations));
        Assert.Single(links.Calls);
    }

    [Fact]
    public void A_permission_error_on_the_link_is_reported()
    {
        var links = new FakeLinks { LinkResult = -1, Error = Eacces };

        Assert.Throws<UnauthorizedAccessException>(() =>
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations));
    }

    [Fact]
    public void A_source_that_cannot_be_removed_takes_the_new_name_back_and_keeps_the_original()
    {
        var links = new FakeLinks { Error = Eacces };
        links.UnlinkResults.Enqueue(-1); // removing the source fails
        links.UnlinkResults.Enqueue(0);  // removing the new name succeeds

        Assert.ThrowsAny<Exception>(() =>
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations));
        Assert.Equal(new[]
        {
            "link /data/a.mkv -> /data/trash/a.mkv",
            "unlink /data/a.mkv",
            "unlink /data/trash/a.mkv",
        }, links.Calls);
    }

    [Fact]
    public void A_cleanup_unlink_failure_is_reported_so_the_caller_knows_the_destination_remains()
    {
        var links = new FakeLinks { ReadIdentity = _ => "dev:42" };
        links.UnlinkResults.Enqueue(-1); // removing the source fails
        links.UnlinkResults.Enqueue(-1); // removing the new name also fails
        links.Errors.Enqueue(Eacces);
        links.Errors.Enqueue(Eio);

        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations));

        Assert.Contains("/data/trash/a.mkv", ex.Message);
        Assert.Contains("remains on disk", ex.Message);
    }

    [Fact]
    public void Rollback_does_not_unlink_a_destination_whose_identity_changed_concurrently()
    {
        var links = new FakeLinks
        {
            Error = Eacces,
            ReadIdentity = path => path == "/data/a.mkv" ? "dev:42" : "dev:99",
        };
        links.UnlinkResults.Enqueue(-1); // removing the source fails

        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            RenameOnly.LinkThenUnlink("/data/a.mkv", "/data/trash/a.mkv", links.Operations));

        Assert.Equal(new[]
        {
            "link /data/a.mkv -> /data/trash/a.mkv",
            "unlink /data/a.mkv",
        }, links.Calls);
        Assert.Contains("left in place", ex.Message);
    }

    [Fact]
    public void Real_linux_syscalls_move_without_replacing_existing_files_or_dangling_symlinks()
    {
        if (!OperatingSystem.IsLinux()) return;

        var dir = Path.Combine(Path.GetTempPath(), $"optimisarr-link-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "café-оригинал.mkv");
            var destination = Path.Combine(dir, "moved-字幕.mkv");
            var existing = Path.Combine(dir, "existing.mkv");
            var dangling = Path.Combine(dir, "dangling.mkv");
            File.WriteAllText(source, "ORIGINAL");
            File.WriteAllText(existing, "KEEP");
            File.CreateSymbolicLink(dangling, Path.Combine(dir, "missing-target.mkv"));

            Assert.Equal(RenameOutcome.DestinationExists,
                RenameOnly.LinkThenUnlink(source, existing, RenameOnly.LinuxLinks));
            Assert.Equal("KEEP", File.ReadAllText(existing));
            Assert.True(File.Exists(source));

            Assert.Equal(RenameOutcome.DestinationExists,
                RenameOnly.LinkThenUnlink(source, dangling, RenameOnly.LinuxLinks));
            Assert.True(File.Exists(source));

            Assert.Equal(RenameOutcome.Renamed,
                RenameOnly.LinkThenUnlink(source, destination, RenameOnly.LinuxLinks));
            Assert.False(File.Exists(source));
            Assert.Equal("ORIGINAL", File.ReadAllText(destination));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
