using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Optimisarr.Sidecar.Tray;

namespace Optimisarr.Sidecar.Core.Tests;

public sealed class TrayMarkupTests
{
    [Fact]
    public void Buttons_with_a_menu_or_tooltip_keep_the_icon_font_on_their_glyph()
    {
        // A WPF button's context menu and tooltip inherit its font. With the icon font set on the
        // button itself, PICARD showed "Open Optimisarr" and "Quit tray" as rows of empty boxes.
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var markup = MonitorMarkup();

        var offenders = markup.Descendants(wpf + "Button")
            .Where(button => button.Attribute("FontFamily")?.Value.Contains("Icons", StringComparison.Ordinal) == true
                && (button.Attribute("ToolTip") is not null || button.Element(wpf + "Button.ContextMenu") is not null))
            .Select(button => button.Attribute("ToolTip")?.Value ?? button.ToString())
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void State_text_exposes_the_connection_hint_to_screen_readers()
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var state = Assert.Single(MonitorMarkup().Descendants(wpf + "TextBlock"),
            text => text.Attribute("Text")?.Value == "{Binding State}");

        Assert.Equal("{Binding ConnectionHint}", state.Attribute("AutomationProperties.HelpText")?.Value);
    }

    [Fact]
    public void Every_status_colour_the_panel_names_is_supplied_by_the_theme()
    {
        // WPF silently ignores a missing dynamic resource, so a typo would only show as a lost colour.
        var known = SidecarTheme.Tokens.Select(token => token.Key)
            .Append(SidecarTheme.SpectrumKey).Append(SidecarTheme.MeterEdgeKey).ToHashSet();
        var named = Regex.Matches(MonitorMarkup().ToString(), @"\{DynamicResource (\w+)\}")
            .Select(match => match.Groups[1].Value)
            .Where(key => !key.EndsWith("Brush", StringComparison.Ordinal)) // Windows' own Fluent resources.
            .Distinct().ToList();

        Assert.Contains("Accent", named);
        Assert.Contains("Orchid", named);
        Assert.Contains(SidecarTheme.SpectrumKey, named);
        Assert.Empty(named.Except(known));
    }

    [Fact]
    public void Progress_bars_bind_one_way_to_the_read_only_readings()
    {
        // RangeBase.Value binds two-way by default, which throws on a property without a setter.
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var values = MonitorMarkup().Descendants(wpf + "ProgressBar")
            .Select(bar => bar.Attribute("Value")?.Value).OfType<string>().ToList();

        Assert.Equal(2, values.Count);
        Assert.All(values, value => Assert.Contains("Mode=OneWay", value));
    }

    [Fact]
    public void The_encoding_spectrum_matches_the_web_stylesheet_in_both_schemes()
    {
        var css = File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "app.css"));
        var declared = Regex.Matches(css, @"--pulse-spectrum:\s*linear-gradient\(90deg,([^;]+)\);")
            .Select(match => match.Groups[1].Value.Split(',')
                .Select(stop => stop.Trim().Split(' ')).ToArray()).ToArray();

        // Pulse (default), Green, and Blue each declare light and dark spectra; the native sidecar
        // tracks the default Pulse light/dark stops and every scheme shares the same stop offsets.
        Assert.Equal(6, declared.Length);
        Assert.Equal(SidecarTheme.Spectrum.Select(stop => stop.Light), declared[0].Select(stop => stop[0]));
        Assert.Equal(SidecarTheme.Spectrum.Select(stop => stop.Dark), declared[1].Select(stop => stop[0]));
        foreach (var scheme in declared)
            Assert.Equal(SidecarTheme.Spectrum.Select(stop => stop.Offset), scheme.Select((stop, index) =>
                stop.Length == 2 ? double.Parse(stop[1].TrimEnd('%'), CultureInfo.InvariantCulture) / 100 : index == 0 ? 0 : 1));
    }

    private static XDocument MonitorMarkup() => XDocument.Load(Path.Combine(RepositoryRoot(), "sidecars", "windows", "src",
        "Optimisarr.Sidecar.Tray", "MonitorWindow.xaml"));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Optimisarr.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
