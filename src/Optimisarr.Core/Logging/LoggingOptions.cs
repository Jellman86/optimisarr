using System.Globalization;

namespace Optimisarr.Core.Logging;

public enum LogSettingSource { Default, Saved, Environment }

/// <summary>
/// One setting as it stands: the value in use, where it came from, and the variable that can set
/// it. A variable that is set but unusable is ignored and reported, never guessed at.
/// </summary>
public sealed record LogSetting<T>(T Value, LogSettingSource Source, string Variable, bool VariableInvalid);

/// <summary>The raw variables, read once at startup.</summary>
public sealed record LoggingEnvironment(string? Level, string? Folder, string? KeepDays, string? MaxMegabytes)
{
    public const string LevelVariable = "OPTIMISARR_LOG_LEVEL";
    public const string FolderVariable = "OPTIMISARR_LOG_DIR";
    public const string KeepDaysVariable = "OPTIMISARR_LOG_KEEP_DAYS";
    public const string MaxMegabytesVariable = "OPTIMISARR_LOG_MAX_MB";

    public static LoggingEnvironment Read(Func<string, string?> variable) => new(
        variable(LevelVariable), variable(FolderVariable), variable(KeepDaysVariable), variable(MaxMegabytesVariable));
}

/// <summary>What the operator last saved in the web app. Null where nothing was saved.</summary>
public sealed record SavedLogging(LogDetail? Level, string? Folder, int? KeepDays, int? MaxMegabytes);

/// <summary>The logging settings in effect: a usable variable, then the saved value, then the default.</summary>
public sealed record LoggingOptions(
    LogSetting<LogDetail> Level,
    LogSetting<string> Folder,
    LogSetting<int> KeepDays,
    LogSetting<int> MaxMegabytes)
{
    public const int DefaultKeepDays = 90;
    public const int DefaultMaxMegabytes = 500;
    public const int LongestKeepDays = 3650;
    public const int SmallestMaxMegabytes = 50;
    public const int LargestMaxMegabytes = 100 * 1024;

    /// <summary>Null when logs are kept until their job is deleted, which is saved as zero.</summary>
    public int? KeepDaysLimit => KeepDays.Value == 0 ? null : KeepDays.Value;

    public long MaxBytes => MaxMegabytes.Value * 1024L * 1024;

    public bool Verbose => Level.Value == LogDetail.Verbose;

    public static bool ValidKeepDays(int days) => days is >= 0 and <= LongestKeepDays;

    public static bool ValidMaxMegabytes(int megabytes) => megabytes is >= SmallestMaxMegabytes and <= LargestMaxMegabytes;

    public static LogDetail? ParseLevel(string? value) =>
        Enum.GetValues<LogDetail>().Cast<LogDetail?>()
            .FirstOrDefault(level => string.Equals(level.ToString(), value?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static LoggingOptions Resolve(LoggingEnvironment environment, SavedLogging saved, string defaultFolder,
        Func<string, LogFolderProblem?> checkFolder) => new(
        Pick(environment.Level, ParseLevel, saved.Level, LogDetail.Normal, LoggingEnvironment.LevelVariable),
        PickFolder(environment.Folder, saved.Folder, defaultFolder, checkFolder),
        Pick(environment.KeepDays, text => ParseWithin(text, ValidKeepDays), Within(saved.KeepDays, ValidKeepDays),
            DefaultKeepDays, LoggingEnvironment.KeepDaysVariable),
        Pick(environment.MaxMegabytes, text => ParseWithin(text, ValidMaxMegabytes), Within(saved.MaxMegabytes, ValidMaxMegabytes),
            DefaultMaxMegabytes, LoggingEnvironment.MaxMegabytesVariable));

    private static LogSetting<T> Pick<T>(string? variableText, Func<string, T?> parse, T? saved, T fallback, string variable)
        where T : struct
    {
        var isSet = !string.IsNullOrWhiteSpace(variableText);
        if (isSet && parse(variableText!) is { } value) return new(value, LogSettingSource.Environment, variable, false);
        return saved is { } kept
            ? new(kept, LogSettingSource.Saved, variable, isSet)
            : new(fallback, LogSettingSource.Default, variable, isSet);
    }

    private static LogSetting<string> PickFolder(string? variableText, string? saved, string fallback, Func<string, LogFolderProblem?> check)
    {
        var isSet = !string.IsNullOrWhiteSpace(variableText);
        if (isSet && check(variableText!.Trim()) is null)
            return new(variableText.Trim(), LogSettingSource.Environment, LoggingEnvironment.FolderVariable, false);
        return !string.IsNullOrWhiteSpace(saved) && check(saved) is null
            ? new(saved, LogSettingSource.Saved, LoggingEnvironment.FolderVariable, isSet)
            : new(fallback, LogSettingSource.Default, LoggingEnvironment.FolderVariable, isSet);
    }

    private static int? ParseWithin(string text, Func<int, bool> valid) =>
        int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var value)
            ? Within(value, valid) : null;

    private static int? Within(int? value, Func<int, bool> valid) => value is { } number && valid(number) ? number : null;
}
