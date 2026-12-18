namespace Optimisarr.Core.Settings;

/// <summary>The animated mark the web UI, favicons and paired sidecar pages show for this server.</summary>
public enum BrandStyle
{
    Precession,
    Stellar,
    Pulse,
    FrameStack,
}

public static class BrandStyles
{
    // Only explicit wire names are valid, never enum numbers or arbitrary asset paths.
    public static bool TryParse(string? value, out BrandStyle style)
    {
        switch (value?.ToLowerInvariant())
        {
            case "precession": style = BrandStyle.Precession; return true;
            case "stellar": style = BrandStyle.Stellar; return true;
            case "pulse": style = BrandStyle.Pulse; return true;
            case "frame-stack": style = BrandStyle.FrameStack; return true;
            default: style = BrandStyle.Precession; return false;
        }
    }

    public static string WireName(BrandStyle style) => style switch
    {
        BrandStyle.Stellar => "stellar",
        BrandStyle.Pulse => "pulse",
        BrandStyle.FrameStack => "frame-stack",
        _ => "precession",
    };
}
