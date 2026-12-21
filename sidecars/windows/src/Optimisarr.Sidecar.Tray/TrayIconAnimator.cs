using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Optimisarr.Core.Settings;
using Forms = System.Windows.Forms;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace Optimisarr.Sidecar.Tray;

internal sealed class TrayIconAnimator : IDisposable
{
    private sealed record SchemeIcons(Icon DarkRest, Icon LightRest, Icon[] DarkFrames, Icon[] LightFrames) : IDisposable
    {
        public void Dispose()
        {
            DarkRest.Dispose();
            LightRest.Dispose();
            foreach (var frame in DarkFrames) frame.Dispose();
            foreach (var frame in LightFrames) frame.Dispose();
        }
    }

    private readonly Forms.NotifyIcon tray;
    private readonly Dictionary<string, SchemeIcons> iconsByScheme = new(StringComparer.Ordinal);
    private readonly DispatcherTimer timer;
    private readonly Stopwatch elapsed = new();
    private bool animationEnabled;
    private readonly Size size;
    private string colourScheme = ColourSchemes.Default;
    private Icon[]? settling;
    private bool working;
    private bool disposed;
    private bool lightSystemTheme;

    internal TrayIconAnimator(Forms.NotifyIcon tray, bool animationEnabled)
    {
        this.tray = tray;
        this.animationEnabled = animationEnabled;
        lightSystemTheme = IsLightSystemTheme();
        size = Forms.SystemInformation.SmallIconSize;
        tray.Icon = RestFrame();
        timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000d / ActivityIconFrame.FramesPerSecond)
        };
        timer.Tick += (_, _) => Paint();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
    }

    internal void SetColourScheme(string? next)
    {
        var normalised = ColourSchemes.Normalise(next);
        if (colourScheme == normalised) return;
        timer.Dispatcher.BeginInvoke(() =>
        {
            if (disposed || colourScheme == normalised) return;
            colourScheme = normalised;
            DisposeSettling();
            if (!(working && animationEnabled)) timer.Stop();
            Paint();
        });
    }

    private SchemeIcons IconsForCurrentScheme()
    {
        if (iconsByScheme.TryGetValue(colourScheme, out var cached)) return cached;
        using var dark = LoadBitmap(SidecarTheme.BrandMotionResource(colourScheme, light: false));
        using var light = LoadBitmap(SidecarTheme.BrandMotionResource(colourScheme, light: true));
        using var lightIdle = LoadBitmap(SidecarTheme.BrandMarkResource(colourScheme, light: true));
        using var darkIdle = LoadBitmap(SidecarTheme.BrandMarkResource(colourScheme, light: false));
        using var darkMark = DrawIcon(darkIdle, size);
        using var lightMark = DrawIcon(lightIdle, size);
        var created = new SchemeIcons(
            IconFromBitmap(darkMark),
            IconFromBitmap(lightMark),
            BuildFrames(dark, size),
            BuildFrames(light, size));
        iconsByScheme[colourScheme] = created;
        return created;
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        timer.Dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            var nextAnimation = SystemParameters.ClientAreaAnimation;
            var nextLight = IsLightSystemTheme();
            if (animationEnabled == nextAnimation && lightSystemTheme == nextLight) return;
            animationEnabled = nextAnimation;
            lightSystemTheme = nextLight;
            timer.Stop();
            DisposeSettling();
            elapsed.Restart();
            if (working && animationEnabled) timer.Start();
            Paint();
        });
    }

    internal void SetWorking(bool next)
    {
        if (working == next) return;
        var prior = working && animationEnabled ? tray.Icon : null;
        working = next;
        timer.Stop();
        DisposeSettling();
        elapsed.Restart();
        if (working && animationEnabled)
        {
            timer.Start();
            Paint();
        }
        else if (prior is not null)
        {
            // Prepare only the six exit frames when work stops. Active ticks merely select icons.
            settling = BuildSettleFrames(prior, RestFrame(), size);
            tray.Text = "Optimisarr Sidecar — click for activity";
            timer.Start();
        }
        else Paint();
    }

    private void Paint()
    {
        if (working && animationEnabled)
            tray.Icon = ActiveFrames()[ActivityIconFrame.Index(true, true, elapsed.Elapsed)];
        else if (settling is not null)
        {
            var index = ActivityIconFrame.SettleIndex(elapsed.Elapsed);
            if (index < ActivityIconFrame.SettleFrames) tray.Icon = settling[index];
            else
            {
                tray.Icon = RestFrame();
                timer.Stop();
                DisposeSettling();
            }
        }
        else tray.Icon = RestFrame();
        tray.Text = working ? "Optimisarr Sidecar — working" : "Optimisarr Sidecar — click for activity";
    }

    private Icon[] ActiveFrames()
    {
        var icons = IconsForCurrentScheme();
        return lightSystemTheme ? icons.LightFrames : icons.DarkFrames;
    }

    private Icon RestFrame()
    {
        var icons = IconsForCurrentScheme();
        return lightSystemTheme ? icons.LightRest : icons.DarkRest;
    }

    private static bool IsLightSystemTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
    }

    private static Bitmap LoadBitmap(string name)
    {
        using var stream = Application.GetResourceStream(new Uri($"pack://application:,,,/Resources/{name}")).Stream;
        using var loaded = new Bitmap(stream);
        return new Bitmap(loaded);
    }

    private static Icon[] BuildFrames(Bitmap sheet, Size size)
    {
        var frames = new Icon[ActivityIconFrame.Count];
        for (var index = 0; index < frames.Length; index++)
        {
            using var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = QualityGraphics(frame))
                graphics.DrawImage(sheet, new Rectangle(Point.Empty, size),
                    new Rectangle(index % 11 * 48, index / 11 * 48, 48, 48), GraphicsUnit.Pixel);
            frames[index] = IconFromBitmap(frame);
        }
        return frames;
    }

    internal static void RenderPreview(string directory)
    {
        Directory.CreateDirectory(directory);
        using var dark = LoadBitmap("BrandMotion.png");
        using var light = LoadBitmap("BrandMotionLight.png");
        using var lightIdle = LoadBitmap("BrandMarkLight.png");
        var size = Forms.SystemInformation.SmallIconSize;
        using var darkIdle = LoadBitmap("BrandMark.png");
        using var darkMark = DrawIcon(darkIdle, size);
        using var lightMark = DrawIcon(lightIdle, size);
        using var darkRest = IconFromBitmap(darkMark);
        using var lightRest = IconFromBitmap(lightMark);
        foreach (var (theme, frames, rest) in new[] {
            ("dark", BuildFrames(dark, size), darkRest),
            ("light", BuildFrames(light, size), lightRest) })
        {
            try
            {
                foreach (var index in new[] { 0, 12, 32, 49, 72, 87 })
                {
                    using var bitmap = frames[index].ToBitmap();
                    bitmap.Save(Path.Combine(directory, $"{theme}-{index:D2}.png"), ImageFormat.Png);
                }
                var exits = BuildSettleFrames(frames[32], rest, size);
                try
                {
                    for (var index = 0; index < exits.Length; index++)
                    {
                        using var bitmap = exits[index].ToBitmap();
                        bitmap.Save(Path.Combine(directory, $"{theme}-settle-{index:D2}.png"), ImageFormat.Png);
                    }
                }
                finally { foreach (var frame in exits) frame.Dispose(); }
            }
            finally { foreach (var frame in frames) frame.Dispose(); }
        }
    }

    private static Icon[] BuildSettleFrames(Icon from, Icon to, Size size)
    {
        using var start = from.ToBitmap();
        using var finish = to.ToBitmap();
        var frames = new Icon[ActivityIconFrame.SettleFrames];
        for (var index = 0; index < frames.Length; index++)
        {
            using var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = QualityGraphics(frame))
            {
                graphics.DrawImage(finish, new Rectangle(Point.Empty, size));
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 1f - (index + 1f) / frames.Length });
                graphics.DrawImage(start, new Rectangle(Point.Empty, size), 0, 0,
                    start.Width, start.Height, GraphicsUnit.Pixel, attributes);
            }
            frames[index] = IconFromBitmap(frame);
        }
        return frames;
    }

    private static Bitmap DrawIcon(Bitmap artwork, Size size)
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var graphics = QualityGraphics(bitmap);
        graphics.DrawImage(artwork, new Rectangle(Point.Empty, size));
        return bitmap;
    }

    private static Graphics QualityGraphics(Bitmap bitmap)
    {
        var graphics = Graphics.FromImage(bitmap);
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        return graphics;
    }

    private static Icon IconFromBitmap(Bitmap bitmap)
    {
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    private void DisposeSettling()
    {
        if (settling is null) return;
        foreach (var frame in settling) frame.Dispose();
        settling = null;
    }

    public void Dispose()
    {
        disposed = true;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        timer.Stop();
        tray.Visible = false;
        tray.Icon = null;
        DisposeSettling();
        foreach (var icons in iconsByScheme.Values) icons.Dispose();
        iconsByScheme.Clear();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
