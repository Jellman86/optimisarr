namespace Optimisarr.Core.Settings;

/// <summary>Keep the appearance wire contract for old clients and paired workers.</summary>
public static class BrandStyles
{
    public const string Current = "pulse";

    public static bool IsKnown(string? value) =>
        value?.Trim().ToLowerInvariant() is Current or "precession" or "stellar" or "frame-stack";
}

/// <summary>Supported web and sidecar colour schemes, shared from the main server to paired workers.</summary>
public static class ColourSchemes
{
    public const string Default = "pulse";
    public const string Green = "green";
    public const string Blue = "blue";

    public static bool IsKnown(string? value) =>
        value?.Trim().ToLowerInvariant() is Default or Green or Blue;

    public static string Normalise(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            Green => Green,
            Blue => Blue,
            _ => Default,
        };
}
