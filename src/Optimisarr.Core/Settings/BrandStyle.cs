namespace Optimisarr.Core.Settings;

/// <summary>Keep the appearance wire contract for old clients and paired workers.</summary>
public static class BrandStyles
{
    public const string Current = "pulse";

    public static bool IsKnown(string? value) =>
        value?.Trim().ToLowerInvariant() is Current or "precession" or "stellar" or "frame-stack";
}
