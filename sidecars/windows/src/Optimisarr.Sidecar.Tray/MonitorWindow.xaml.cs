using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Optimisarr.Core.Settings;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Tray;

public partial class MonitorWindow : Window
{
    private readonly MonitorViewModel model = new();
    private readonly bool live;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim requests = new(1, 1);
    private readonly DispatcherTimer brandTimer;
    private readonly Stopwatch brandElapsed = new();
    private readonly Dictionary<(string Scheme, bool Light), BitmapSource[]> brandMotionFrames = new();
    private bool initialized;
    private System.Windows.Forms.Screen? anchorScreen;
    private bool positioning;
    private string colourScheme = ColourSchemes.Default;
    private bool lightTheme;
    private BitmapSource? staticBrandMark;

    public MonitorWindow(bool live = true)
    {
        this.live = live;
        InitializeComponent();
        DataContext = model;
        brandTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000d / ActivityIconFrame.FramesPerSecond)
        };
        brandTimer.Tick += (_, _) => PaintBrandIcon();
        ApplyTheme();
        LoginToggle.IsChecked = live && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "OptimisarrSidecarTray", null) is not null;
        initialized = true;
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            UpdateBrandAnimation();
            if (!live) return;
            if (IsVisible) _ = RefreshAsync(CurrentReadCommand());
            else { model.ClearPreviews(); _ = StopPreviewsAsync(); }
        };
        if (live) SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) =>
        {
            brandTimer.Stop();
            if (live) SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            lifetime.Cancel();
        };
        SizeChanged += (_, _) => QueuePosition();
        DpiChanged += (_, _) => QueuePosition();
        if (live) _ = PollAsync();
    }

    public void ShowAtTray()
    {
        if (IsVisible) { Hide(); return; }
        anchorScreen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        ApplyTheme();
        Opacity = 0;
        Show();
        PositionAtTray();
        Opacity = 1;
        Activate();
    }

    private void QueuePosition()
    {
        if (IsVisible && anchorScreen is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PositionAtTray));
    }

    private void PositionAtTray()
    {
        if (positioning || !IsVisible || anchorScreen is null) return;
        positioning = true;
        try
        {
            var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(item => item.DeviceName == anchorScreen.DeviceName)
                ?? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            anchorScreen = screen;
            var hwnd = new WindowInteropHelper(this).Handle;
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
            MaxHeight = Math.Max(180, (screen.WorkingArea.Height - 8) / dpi);
            BodyScroll.MaxHeight = Math.Max(80, Math.Min(565, MaxHeight - 158));
            UpdateLayout();
            if (!GetWindowRect(hwnd, out var bounds)) return;
            var work = screen.WorkingArea;
            var full = screen.Bounds;
            var point = TrayPlacement.Place(new(full.Left, full.Top, full.Right, full.Bottom),
                new(work.Left, work.Top, work.Right, work.Bottom), bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(point.Left), (int)Math.Round(point.Top), 0, 0,
                0x0001 | 0x0004 | 0x0010); // Preserve size, z-order and activation while anchoring.
        }
        finally { positioning = false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal async Task VerifyAnchoringAsync()
    {
        ShowAtTray();
        foreach (var page in new[] { ActivityPage, PreferencesPage, ActivityPage, DiagnosticsPage, ActivityPage })
        {
            Page(page);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            PositionAtTray();
            var work = anchorScreen!.WorkingArea;
            GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds);
            if (bounds.Bottom > work.Bottom || bounds.Top < work.Top || Math.Abs(bounds.Bottom - (work.Bottom - 4)) > 2)
                throw new InvalidOperationException("Popup lost its taskbar anchor after navigation.");
        }
        foreach (var expanded in new[] { true, false, true, false })
        {
            ProcessingDetails.IsExpanded = expanded;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            PositionAtTray();
            GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds);
            if (Math.Abs(bounds.Bottom - (anchorScreen!.WorkingArea.Bottom - 4)) > 2)
                throw new InvalidOperationException("Popup lost its taskbar anchor after disclosure.");
        }
        Hide();
    }

    internal void SetColourScheme(string? next)
    {
        var normalised = ColourSchemes.Normalise(next);
        if (colourScheme == normalised) return;
        colourScheme = normalised;
        ApplyTheme();
    }

    internal void ApplyTheme(bool? forcedLight = null)
    {
        var light = forcedLight ?? (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int value && value != 0);
        lightTheme = light;
        // Everything but the status tones is Windows' Fluent theme, following the system; only a
        // render forces a scheme (MonitorRenderer sets the application's theme mode to match).
        var brandUri = new Uri($"pack://application:,,,/Resources/{SidecarTheme.BrandMarkResource(colourScheme, light)}");
        var mark = new BitmapImage(brandUri);
        mark.Freeze();
        staticBrandMark = mark;
        Icon = BitmapFrame.Create(brandUri);
        var tokens = SidecarTheme.TokensFor(colourScheme);
        foreach (var token in tokens)
        {
            var (a, r, g, b) = SidecarTheme.Parse(light ? token.Light : token.Dark);
            Resources[token.Key] = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        }
        var spectrum = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        foreach (var stop in SidecarTheme.SpectrumFor(colourScheme))
        {
            var (a, r, g, b) = SidecarTheme.Parse(light ? stop.Light : stop.Dark);
            spectrum.GradientStops.Add(new GradientStop(Color.FromArgb(a, r, g, b), stop.Offset));
        }
        Resources[SidecarTheme.SpectrumKey] = spectrum;
        Resources[SidecarTheme.MeterEdgeKey] = Brushes.Transparent;
        if (SystemParameters.HighContrast)
        {
            // A contrast theme states its own colours; a tinted chip would fight them.
            foreach (var token in tokens)
                Resources[token.Key] = token.Key.EndsWith("Soft", StringComparison.Ordinal) ? SystemColors.WindowBrush : SystemColors.WindowTextBrush;
            Resources[SidecarTheme.SpectrumKey] = SystemColors.WindowTextBrush;
            Resources[SidecarTheme.MeterEdgeKey] = SystemColors.WindowTextBrush;
            CardBackdropImage.Visibility = Visibility.Collapsed;
            CardBackdropScrim.Fill = Brushes.Transparent;
        }
        else
        {
            CardBackdropImage.Visibility = Visibility.Visible;
            CardBackdropImage.Opacity = light ? 0.20 : 0.30;
            var scrim = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            scrim.GradientStops.Add(new GradientStop(light ? Color.FromArgb(0xD6, 0xF8, 0xF8, 0xFA) : Color.FromArgb(0xB8, 0x20, 0x20, 0x24), 0));
            scrim.GradientStops.Add(new GradientStop(light ? Color.FromArgb(0x99, 0xF8, 0xF8, 0xFA) : Color.FromArgb(0x70, 0x20, 0x20, 0x24), 1));
            scrim.Freeze();
            CardBackdropScrim.Fill = scrim;
        }
        PaintBrandIcon();
        UpdateBrandAnimation();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (lifetime.IsCancellationRequested) return;
            ApplyTheme();
        });
    }

    private bool ShouldAnimateBrand => live && IsVisible && model.Working && SystemParameters.ClientAreaAnimation;

    private void UpdateBrandAnimation()
    {
        if (ShouldAnimateBrand)
        {
            if (!brandTimer.IsEnabled)
            {
                brandElapsed.Restart();
                brandTimer.Start();
            }
            PaintBrandIcon();
        }
        else
        {
            brandTimer.Stop();
            if (staticBrandMark is not null) BrandImage.Source = staticBrandMark;
        }
    }

    private void PaintBrandIcon()
    {
        if (!ShouldAnimateBrand)
        {
            if (staticBrandMark is not null) BrandImage.Source = staticBrandMark;
            return;
        }
        var frames = MotionFramesFor(colourScheme, lightTheme);
        var index = ActivityIconFrame.Index(true, true, brandElapsed.Elapsed);
        BrandImage.Source = frames[index];
    }

    private BitmapSource[] MotionFramesFor(string scheme, bool light)
    {
        var key = (scheme, light);
        if (brandMotionFrames.TryGetValue(key, out var cached)) return cached;
        var sheetUri = new Uri($"pack://application:,,,/Resources/{SidecarTheme.BrandMotionResource(scheme, light)}");
        var sheet = new BitmapImage();
        sheet.BeginInit();
        sheet.UriSource = sheetUri;
        sheet.CacheOption = BitmapCacheOption.OnLoad;
        sheet.EndInit();
        sheet.Freeze();
        var frames = new BitmapSource[ActivityIconFrame.Count];
        for (var i = 0; i < frames.Length; i++)
        {
            var cropped = new CroppedBitmap(sheet, new Int32Rect(i % 11 * 48, i / 11 * 48, 48, 48));
            cropped.Freeze();
            frames[i] = cropped;
        }
        brandMotionFrames[key] = frames;
        return frames;
    }

    private void CardBackdropLayer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        CardBackdropLayer.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 7, 7);
    }

    private async Task PollAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                if (IsVisible) await RefreshAsync(CurrentReadCommand());
                await Task.Delay(2000, lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RefreshAsync(byte command)
    {
        if (command is MonitorProtocol.Read or MonitorProtocol.ReadPreview)
        {
            if (!await requests.WaitAsync(0)) return;
        }
        else
        {
            try { await requests.WaitAsync(lifetime.Token); }
            catch (OperationCanceledException) { return; }
        }
        try
        {
            var snapshot = await MonitorClient.RequestAsync(command, lifetime.Token);
            if (!IsVisible || ActivityPage.Visibility != Visibility.Visible)
                snapshot = snapshot with { Jobs = snapshot.Jobs.Select(job => job with { PreviewJpeg = null, ArtworkBytes = null }).ToArray() };
            model.Update(snapshot);
            SetColourScheme(snapshot.ColourScheme);
            UpdateBrandAnimation();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            model.Disconnect("The worker is unavailable. Live readings have been cleared; try Start worker in Preferences.");
            UpdateBrandAnimation();
        }
        finally { requests.Release(); }
    }

    private byte CurrentReadCommand() => ActivityPage.Visibility == Visibility.Visible
        ? MonitorProtocol.ReadPreview : MonitorProtocol.Read;

    private async Task StopPreviewsAsync()
    {
        try { await MonitorClient.RequestAsync(MonitorProtocol.EndPreview, lifetime.Token); }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (model.Snapshot?.ShutdownArmed == true) return;
        await RefreshAsync(model.Snapshot?.Paused == true ? MonitorProtocol.Resume : MonitorProtocol.Pause);
        if (IsVisible && ActivityPage.Visibility == Visibility.Visible) await RefreshAsync(MonitorProtocol.ReadPreview);
    }
    private async void Shutdown_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync(model.Snapshot?.ShutdownArmed == true ? MonitorProtocol.CancelShutdown : MonitorProtocol.ArmShutdown);
    }
    private void Back_Click(object sender, RoutedEventArgs e) => Page(ActivityPage);
    private void Preferences_Click(object sender, RoutedEventArgs e) => Page(PreferencesPage);
    private void Diagnostics_Click(object sender, RoutedEventArgs e) => Page(DiagnosticsPage);
    private void Page(StackPanel selected)
    {
        foreach (var page in new[] { ActivityPage, PreferencesPage, DiagnosticsPage }) page.Visibility = page == selected ? Visibility.Visible : Visibility.Collapsed;
        if (!live) return;
        if (selected == ActivityPage && IsVisible) _ = RefreshAsync(MonitorProtocol.ReadPreview);
        else { model.ClearPreviews(); _ = StopPreviewsAsync(); }
    }
    private void More_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }
    private void OpenRelease_Click(object sender, RoutedEventArgs e)
    {
        if (model.UpdateReleasePage is { } page) Open(page.AbsoluteUri);
    }
    private void OpenServer_Click(object sender, RoutedEventArgs e)
    {
        if (MonitorProtocol.ServerUri(model.Snapshot?.ServerAddress) is { } uri) Open(uri.AbsoluteUri);
    }
    private void Events_Click(object sender, RoutedEventArgs e) => Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "eventvwr.msc"));
    private void Quit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
    private void Pair_Click(object sender, RoutedEventArgs e) => Elevate("--setup");
    private void Start_Click(object sender, RoutedEventArgs e) => Elevate("--start-worker");
    private void Settings_Click(object sender, RoutedEventArgs e) => Elevate("--settings");
    private static string TrayExecutable => Path.Combine(AppContext.BaseDirectory, "Optimisarr.Sidecar.Tray.exe");

    private void Elevate(string command)
    {
        try
        {
            var start = new ProcessStartInfo(TrayExecutable) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add(command);
            Process.Start(start);
            ActionMessage.Text = "Complete the administrator action, then return here.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ActionMessage.Text = "The administrator action was cancelled or could not start."; }
    }
    private void Login_Changed(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (LoginToggle.IsChecked == true) key.SetValue("OptimisarrSidecarTray", "\"" + TrayExecutable + "\"");
            else key.DeleteValue("OptimisarrSidecarTray", false);
            ActionMessage.Text = "Sign-in preference saved.";
        }
        catch (Exception problem) when (problem is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { ActionMessage.Text = "Windows could not save the sign-in preference."; }
    }
    private void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { model.Disconnect("Windows could not open the requested application."); }
    }
}
