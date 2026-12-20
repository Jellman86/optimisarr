using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LoggingOptionsTests
{
    private static LoggingOptions Resolve(LoggingEnvironment? environment = null, SavedLogging? saved = null,
        Func<string, LogFolderProblem?>? check = null) =>
        LoggingOptions.Resolve(environment ?? new(null, null, null, null), saved ?? new(null, null, null, null), "/config/logs", check ?? (_ => null));

    [Fact]
    public void Nothing_set_gives_the_defaults()
    {
        var options = Resolve();
        Assert.Equal((LogDetail.Normal, LogSettingSource.Default), (options.Level.Value, options.Level.Source));
        Assert.Equal("/config/logs", options.Folder.Value);
        Assert.Equal(90, options.KeepDays.Value);
        Assert.Equal(500, options.MaxMegabytes.Value);
    }

    [Theory]
    [InlineData("verbose", LogDetail.Verbose)]
    [InlineData(" Normal ", LogDetail.Normal)]
    public void A_level_variable_wins_over_the_saved_value(string value, LogDetail expected)
    {
        var options = Resolve(new(value, null, null, null), new(expected == LogDetail.Normal ? LogDetail.Verbose : LogDetail.Normal, null, null, null));
        Assert.Equal((expected, LogSettingSource.Environment, false), (options.Level.Value, options.Level.Source, options.Level.VariableInvalid));
        Assert.Equal("OPTIMISARR_LOG_LEVEL", options.Level.Variable);
    }

    [Theory]
    [InlineData("loud")]
    [InlineData("1")]
    public void An_invalid_level_variable_is_ignored_and_reported(string value)
    {
        var options = Resolve(new(value, null, null, null), new(LogDetail.Verbose, null, null, null));
        Assert.Equal((LogDetail.Verbose, LogSettingSource.Saved, true), (options.Level.Value, options.Level.Source, options.Level.VariableInvalid));
    }

    [Theory]
    [InlineData("0", 0, true)]
    [InlineData("3650", 3650, true)]
    [InlineData("3651", 90, false)]
    [InlineData("-1", 90, false)]
    [InlineData("1.5", 90, false)]
    public void Keep_days_accepts_zero_to_3650(string value, int expected, bool valid)
    {
        var keep = Resolve(new(null, null, value, null)).KeepDays;
        Assert.Equal((expected, !valid), (keep.Value, keep.VariableInvalid));
    }

    [Theory]
    [InlineData("50", 50, true)]
    [InlineData("102400", 102400, true)]
    [InlineData("49", 500, false)]
    [InlineData("102401", 500, false)]
    [InlineData("lots", 500, false)]
    public void The_size_limit_accepts_50_MB_to_100_GB(string value, int expected, bool valid)
    {
        var max = Resolve(new(null, null, null, value)).MaxMegabytes;
        Assert.Equal((expected, !valid), (max.Value, max.VariableInvalid));
    }

    [Fact]
    public void An_unsafe_folder_variable_falls_back_to_the_saved_folder()
    {
        var folder = Resolve(new(null, "/media/films/logs", null, null), new(null, "/mnt/logs", null, null),
            path => path.StartsWith("/media", StringComparison.Ordinal) ? LogFolderProblem.OverlapsLibrary : null).Folder;
        Assert.Equal(("/mnt/logs", LogSettingSource.Saved, true), (folder.Value, folder.Source, folder.VariableInvalid));
    }

    [Fact]
    public void A_blank_variable_is_the_same_as_none()
    {
        var options = Resolve(new(" ", "", " ", ""));
        Assert.False(options.Level.VariableInvalid || options.Folder.VariableInvalid || options.KeepDays.VariableInvalid || options.MaxMegabytes.VariableInvalid);
        Assert.Equal(LogSettingSource.Default, options.Level.Source);
    }
}
