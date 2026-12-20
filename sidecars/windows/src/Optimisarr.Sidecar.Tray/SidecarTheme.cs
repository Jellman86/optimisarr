using System;
using System.Collections.Generic;
using System.Globalization;
using Optimisarr.Core.Settings;

namespace Optimisarr.Sidecar.Tray;

/// <summary>
/// The colours of what a state means.
/// </summary>
/// <remarks>
/// Everything else in the tray is Windows' own Fluent theme, so it looks like the PC it runs on
/// and follows its light, dark, accent and contrast settings. The exception is a state: the web
/// interface, this tray and the Mac menu say "working", "no server" and "revoked" in the same
/// colours, chosen to stay apart under colour-blindness: a connected, working or checking
/// machine follows the server's chosen colour scheme (Pulse violet by default, or Green / Blue),
/// a hold-up gold, a fault raspberry. Each default Pulse value is written exactly as
/// <c>web/src/app.css</c> writes it, with the token named in the comment;
/// <c>scripts/tests/test_sidecar_theme.py</c> fails if this file, the Mac menu's
/// <c>Instrument.swift</c> and the stylesheet drift apart. The key is the XAML resource name.
/// </remarks>
internal static class SidecarTheme
{
    internal sealed record Token(string Key, string Light, string Dark);

    internal sealed record SpectrumStop(double Offset, string Light, string Dark);

    internal const string SpectrumKey = "PulseSpectrum";
    /// <summary>A meter track's outline: invisible normally, drawn under a contrast theme.</summary>
    internal const string MeterEdgeKey = "MeterEdge";

    /// <summary>The stylesheet's --pulse-spectrum, left to right: what encoding is drawn in.</summary>
    internal static readonly IReadOnlyList<SpectrumStop> Spectrum =
    [
        new(0, Light: "#7135c9", Dark: "#a779ff"),
        new(0.34, Light: "#ad259d", Dark: "#e16cde"),
        new(0.64, Light: "#cc275a", Dark: "#ff7192"),
        new(0.84, Light: "#c34b24", Dark: "#ff9162"),
        new(1, Light: "#a66b00", Dark: "#ffcc57"),
    ];

    private static readonly IReadOnlyList<SpectrumStop> GreenSpectrum =
    [
        new(0, Light: "#00668c", Dark: "#38b9e2"),
        new(0.34, Light: "#007b79", Dark: "#22d6c0"),
        new(0.64, Light: "#008261", Dark: "#40e797"),
        new(0.84, Light: "#33812e", Dark: "#86ed63"),
        new(1, Light: "#568020", Dark: "#c8f463"),
    ];

    private static readonly IReadOnlyList<SpectrumStop> BlueSpectrum =
    [
        new(0, Light: "#573ad3", Dark: "#a088ff"),
        new(0.34, Light: "#2454d5", Dark: "#6b98ff"),
        new(0.64, Light: "#006cc6", Dark: "#45baff"),
        new(0.84, Light: "#0076a1", Dark: "#36def8"),
        new(1, Light: "#007e83", Dark: "#60f4e4"),
    ];

    internal static readonly IReadOnlyList<Token> Tokens =
    [
        new("Accent", Light: "#6d32bf", Dark: "#c3a6ff"),                                  // --accent
        new("AccentStrong", Light: "#522494", Dark: "#e2d2ff"),                            // --accent-strong
        new("AccentSoft", Light: "rgba(113, 53, 201, 0.10)", Dark: "rgba(185, 153, 255, 0.15)"), // --accent-soft
        new("Orchid", Light: "#922789", Dark: "#eb9ce9"),                                  // --pulse-orchid
        new("Ok", Light: "#6d32bf", Dark: "#c3a6ff"),                                      // --ok
        new("OkStrong", Light: "#522494", Dark: "#e2d2ff"),                                // --ok-strong
        new("OkSoft", Light: "rgba(113, 53, 201, 0.10)", Dark: "rgba(185, 153, 255, 0.15)"),   // --ok-soft
        new("Warn", Light: "#815d00", Dark: "#ffc760"),                                    // --warn
        new("WarnStrong", Light: "#5c4200", Dark: "#fde7a2"),                              // --warn-strong
        new("WarnSoft", Light: "rgba(214, 160, 0, 0.17)", Dark: "rgba(255, 199, 96, 0.14)"), // --warn-soft
        new("Bad", Light: "#c41663", Dark: "#ff7192"),                                     // --bad
        new("BadStrong", Light: "#971348", Dark: "#ffcad6"),                               // --bad-strong
        new("BadSoft", Light: "rgba(196, 22, 99, 0.08)", Dark: "rgba(255, 113, 146, 0.11)"), // --bad-soft
        new("Info", Light: "#4f4f57", Dark: "#b4b4bb"),                                    // --info
        new("InfoStrong", Light: "#2c2c31", Dark: "#e6e6eb"),                              // --info-strong
        new("InfoSoft", Light: "rgba(118, 118, 128, 0.13)", Dark: "rgba(142, 142, 150, 0.18)"), // --info-soft
    ];

    private static readonly IReadOnlyList<Token> GreenOverrides =
    [
        new("Accent", Light: "#006e6b", Dark: "#62ebbc"),
        new("AccentStrong", Light: "#00453e", Dark: "#a1f8d5"),
        new("AccentSoft", Light: "rgba(0, 123, 85, 0.11)", Dark: "rgba(54, 226, 161, 0.14)"),
        new("Orchid", Light: "#00648b", Dark: "#63d4ff"),
        new("Ok", Light: "#006e6b", Dark: "#62ebbc"),
        new("OkStrong", Light: "#00453e", Dark: "#a1f8d5"),
        new("OkSoft", Light: "rgba(0, 123, 85, 0.11)", Dark: "rgba(54, 226, 161, 0.14)"),
    ];

    private static readonly IReadOnlyList<Token> BlueOverrides =
    [
        new("Accent", Light: "#194fbe", Dark: "#8ebaff"),
        new("AccentStrong", Light: "#133d97", Dark: "#c3ddff"),
        new("AccentSoft", Light: "rgba(30, 91, 212, 0.10)", Dark: "rgba(91, 155, 255, 0.16)"),
        new("Orchid", Light: "#006884", Dark: "#56e1f5"),
        new("Ok", Light: "#194fbe", Dark: "#8ebaff"),
        new("OkStrong", Light: "#133d97", Dark: "#c3ddff"),
        new("OkSoft", Light: "rgba(30, 91, 212, 0.10)", Dark: "rgba(91, 155, 255, 0.16)"),
    ];

    internal static IReadOnlyList<SpectrumStop> SpectrumFor(string? scheme) =>
        ColourSchemes.Normalise(scheme) switch
        {
            ColourSchemes.Green => GreenSpectrum,
            ColourSchemes.Blue => BlueSpectrum,
            _ => Spectrum,
        };

    internal static IReadOnlyList<Token> TokensFor(string? scheme)
    {
        var overrides = ColourSchemes.Normalise(scheme) switch
        {
            ColourSchemes.Green => GreenOverrides,
            ColourSchemes.Blue => BlueOverrides,
            _ => null,
        };
        if (overrides is null) return Tokens;
        var map = new Dictionary<string, Token>(StringComparer.Ordinal);
        foreach (var token in overrides) map[token.Key] = token;
        var result = new Token[Tokens.Count];
        for (var i = 0; i < Tokens.Count; i++)
            result[i] = map.TryGetValue(Tokens[i].Key, out var replacement) ? replacement : Tokens[i];
        return result;
    }

    internal static string BrandMarkResource(string? scheme, bool light) =>
        $"BrandMark{SchemeSuffix(scheme)}{(light ? "Light" : string.Empty)}.png";

    internal static string BrandMotionResource(string? scheme, bool light) =>
        $"BrandMotion{SchemeSuffix(scheme)}{(light ? "Light" : string.Empty)}.png";

    private static string SchemeSuffix(string? scheme) =>
        ColourSchemes.Normalise(scheme) switch
        {
            ColourSchemes.Green => "Green",
            ColourSchemes.Blue => "Blue",
            _ => string.Empty,
        };

    /// <summary>A colour written as the stylesheet writes it: <c>#rrggbb</c> or <c>rgba(r, g, b, a)</c>.</summary>
    internal static (byte A, byte R, byte G, byte B) Parse(string css)
    {
        var text = css.Trim().ToLowerInvariant();
        if (text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return (255, (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
        if (text.StartsWith("rgba(", StringComparison.Ordinal) && text.EndsWith(')'))
        {
            var parts = text[5..^1].Split(',');
            if (parts.Length == 4
                && byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
                && byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var g)
                && byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha)
                && alpha is >= 0 and <= 1)
                return ((byte)Math.Round(alpha * 255), r, g, b);
        }
        throw new FormatException("Unsupported colour token: " + css);
    }
}
