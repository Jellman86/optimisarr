using Optimisarr.Api.Replacement;

namespace Optimisarr.Tests;

/// <summary>
/// Fork: Unraid's user shares (shfs, FUSE) answer renameat2(RENAME_NOREPLACE) with EINVAL, which made
/// every quarantine move a full copy. The fallback links the destination name (which can never replace
/// an existing file) and then removes the source name. These tests drive it through fake syscalls so
/// they run on every platform.
/// </summary>
public sealed class RenameLinkFallbackTests
{
    // Linux errno values.
    private const int Eperm = 1, Eacces = 13, Eexist = 17, Exdev = 18, Emlink = 31;

    private sealed class FakeLinks
    {
        public List<string> Calls { get; } = [];
        public int LinkResult { get; set; }
        public Queue<int> UnlinkResults { get; } = new();
        public int Error { get; set; }

        public RenameOnly.LinkOperations Operations => new(
            (source, destination) => { Calls.Add($"link {source} -> {destination}"); return LinkResult; },
            path => { Calls.Add($"unlink {path}"); return UnlinkResults.Count > 0 ? UnlinkResults.Dequeue() : 0; },
            () => Error);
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
}
