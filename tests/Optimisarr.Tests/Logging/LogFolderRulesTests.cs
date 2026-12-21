using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LogFolderRulesTests
{
    private static string Rooted(string unixPath) =>
        OperatingSystem.IsWindows() ? @"C:\" + unixPath.TrimStart('/').Replace('/', '\\') : unixPath;

    private static LogFolderProblem? Check(string? path) =>
        LogFolderRules.Check(path, [Rooted("/media/films"), Rooted("/media/tv")], Rooted("/scratch/work"), Rooted("/scratch/trash"));

    [Theory]
    [InlineData("/config/logs")]
    [InlineData("/mnt/logs/optimisarr/")]
    [InlineData("/media/films-logs")]
    [InlineData("/scratch/logs")]
    public void A_separate_folder_is_accepted(string path) => Assert.Null(Check(Rooted(path)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("logs")]
    [InlineData("./logs")]
    [InlineData("/media/../media/logs")]
    public void It_must_be_a_plain_absolute_path(string? path) =>
        Assert.Equal(LogFolderProblem.NotAbsolute, Check(path is not null && path.StartsWith('/') ? Rooted(path) : path));

    [Theory]
    [InlineData("/media/films")]
    [InlineData("/media/films/")]
    [InlineData("/media/films/logs")]
    [InlineData("/media")]
    [InlineData("/")]
    public void It_cannot_overlap_a_library(string path) => Assert.Equal(LogFolderProblem.OverlapsLibrary, Check(Rooted(path)));

    [Theory]
    [InlineData("/scratch/work/logs")]
    [InlineData("/scratch/trash")]
    [InlineData("/scratch")]
    public void It_cannot_overlap_the_work_or_quarantine_folder(string path) =>
        Assert.Equal(LogFolderProblem.OverlapsWorkOrQuarantine, Check(Rooted(path)));

    [Fact]
    public void A_symlink_pointing_into_a_library_is_rejected()
    {
        var root = Directory.CreateTempSubdirectory("optimisarr-log-link-").FullName;
        try
        {
            var library = Path.Combine(root, "films");
            Directory.CreateDirectory(Path.Combine(library, "nested"));
            var link = Path.Combine(root, "logs-link");
            try
            {
                Directory.CreateSymbolicLink(link, library);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            Assert.Equal(LogFolderProblem.OverlapsLibrary,
                LogFolderRules.Check(link, [library], Path.Combine(root, "work"), Path.Combine(root, "trash")));
            Assert.Equal(LogFolderProblem.OverlapsLibrary,
                LogFolderRules.Check(Path.Combine(link, "nested", "logs"), [library], Path.Combine(root, "work"), Path.Combine(root, "trash")));

            // Chained symlinks where the link target traverses another symlink.
            var alias = Path.Combine(root, "alias");
            Directory.CreateSymbolicLink(alias, root);
            var chained = Path.Combine(root, "chained-link");
            Directory.CreateSymbolicLink(chained, Path.Combine(alias, "films", "nested"));
            Assert.Equal(LogFolderProblem.OverlapsLibrary,
                LogFolderRules.Check(chained, [library], Path.Combine(root, "work"), Path.Combine(root, "trash")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
