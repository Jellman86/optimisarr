using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Optimisarr.Sidecar.Core.Session;
using Optimisarr.Sidecar.Service;
using Forms = System.Windows.Forms;

namespace Optimisarr.Sidecar.Tray;

public sealed class TrayApp : Application
{
    private Forms.NotifyIcon? tray;
    private TrayIconAnimator? trayIcon;
    private Forms.ToolStripMenuItem? shutdownItem;
    private readonly CancellationTokenSource activityLifetime = new();
    private Mutex? singleInstance;

    [STAThread]
    public static void Main(string[] args)
    {
        // Windows 11's Fluent controls and colours throughout, following the system's light,
        // dark, accent and contrast settings. WPF still labels ThemeMode an evaluation API (WPF0001)
        // although it ships in .NET 10; it is the only supported way to opt into Fluent, so the
        // diagnostic is suppressed here and where MonitorRenderer forces a scheme, nowhere else.
#pragma warning disable WPF0001
        var app = new TrayApp { ShutdownMode = ShutdownMode.OnExplicitShutdown, ThemeMode = ThemeMode.System };
#pragma warning restore WPF0001
        app.Startup += async (_, _) => await app.StartAsync(args);
        app.Exit += (_, _) => { app.activityLifetime.Cancel(); app.trayIcon?.Dispose(); app.tray?.Dispose(); app.singleInstance?.Dispose(); };
        app.Run();
    }

    private async Task StartAsync(string[] args)
    {
        if (args.Contains("--verify-popover"))
        {
            var verification = new MonitorWindow(live: false);
            try { await verification.VerifyAnchoringAsync(); Shutdown(0); }
            catch (Exception error) { Console.Error.WriteLine(error.Message); Shutdown(1); }
            finally { verification.Close(); }
            return;
        }
        if (args.Contains("--render-monitor"))
        {
            var index = Array.IndexOf(args, "--render-monitor");
            if (index + 1 < args.Length) MonitorRenderer.Render(args[index + 1]);
            Shutdown();
            return;
        }
        if (args.Contains("--render-tray-motion"))
        {
            var index = Array.IndexOf(args, "--render-tray-motion");
            if (index + 1 < args.Length) TrayIconAnimator.RenderPreview(args[index + 1]);
            Shutdown();
            return;
        }
        if (args.Contains("--export-diagnostics"))
        {
            if (IsAdministrator()) ExportLocalDiagnostics();
            else MessageBox.Show("Administrator access is required to read the worker's private diagnostic journal.", "Optimisarr Sidecar");
            Shutdown(); return;
        }
        if (args.Contains("--setup") || args.Contains("--start-worker") || args.Contains("--settings"))
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            { MessageBox.Show("Run this action as administrator.", "Optimisarr Sidecar"); Shutdown(); return; }
            if (args.Contains("--setup")) ShowSetup();
            else if (args.Contains("--settings")) await ShowSettingsAsync();
            else
            {
                try { await StartWorkerAsync(); }
                catch (Exception e) { MessageBox.Show("Could not start the worker: " + e.Message, "Optimisarr Sidecar"); }
                Shutdown();
            }
            return;
        }
        singleInstance = new Mutex(true, "Local\\Optimisarr.Sidecar.Tray", out var created);
        if (!created) { Shutdown(); return; }
        var window = new MonitorWindow();
        MainWindow = window;
        using var resource = GetResourceStream(new Uri("pack://application:,,,/Resources/AppIcon.ico")).Stream;
        using var sourceIcon = new System.Drawing.Icon(resource);
        tray = new Forms.NotifyIcon { Text = "Optimisarr Sidecar — click for activity" };
        trayIcon = new TrayIconAnimator(tray, sourceIcon, SystemParameters.ClientAreaAnimation);
        tray.Visible = true;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Dispatcher.Invoke(window.ShowAtTray); };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open compact monitor", null, (_, _) => Dispatcher.Invoke(window.ShowAtTray));
        shutdownItem = new Forms.ToolStripMenuItem("Shut down when work is complete");
        shutdownItem.Click += async (_, _) =>
        {
            try
            {
                var armed = shutdownItem.Text == "Cancel shutdown";
                await MonitorClient.RequestAsync(armed ? MonitorProtocol.CancelShutdown : MonitorProtocol.ArmShutdown, activityLifetime.Token);
                await Dispatcher.InvokeAsync(() => { if (!window.IsVisible) window.ShowAtTray(); });
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Forms.MessageBox.Show("Could not contact the worker: " + error.Message, "Optimisarr Sidecar");
            }
        };
        menu.Items.Add(shutdownItem);
        menu.Items.Add("Work folder & jobs… (administrator)", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (IsAdministrator()) { _ = ShowSettingsAsync(shutdownOnClose: false); return; }
            try
            {
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Optimisarr.Sidecar.Tray.exe"))
                { UseShellExecute = true, Verb = "runas" };
                start.ArgumentList.Add("--settings");
                Process.Start(start);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            { Forms.MessageBox.Show("Administrator access was cancelled or could not start.", "Optimisarr Sidecar"); }
        }));
        menu.Items.Add("Export local diagnostics… (administrator)", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (IsAdministrator()) { ExportLocalDiagnostics(); return; }
            try
            {
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Optimisarr.Sidecar.Tray.exe"))
                { UseShellExecute = true, Verb = "runas" };
                start.ArgumentList.Add("--export-diagnostics");
                Process.Start(start);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            { Forms.MessageBox.Show("Diagnostic export was cancelled or administrator access could not start.", "Optimisarr Sidecar"); }
        }));
        menu.Items.Add("Quit tray — keep worker running", null, (_, _) => Dispatcher.Invoke(Shutdown));
        tray.ContextMenuStrip = menu;
        _ = WatchActivityAsync();
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void ExportLocalDiagnostics()
    {
        using var save = new Forms.SaveFileDialog
        {
            Filter = "Diagnostic JSON|*.json",
            FileName = "optimisarr-sidecar-diagnostics.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            RestoreDirectory = true,
        };
        if (save.ShowDialog() != Forms.DialogResult.OK) return;
        try
        {
            var journal = new DiagnosticJournal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Optimisarr", "Sidecar"), readOnly: true);
            File.WriteAllBytes(save.FileName, journal.Export());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Forms.MessageBox.Show("Could not export diagnostics: " + error.Message, "Optimisarr Sidecar"); }
    }

    private async Task WatchActivityAsync()
    {
        try
        {
            while (!activityLifetime.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await MonitorClient.RequestAsync(MonitorProtocol.Read, activityLifetime.Token);
                    trayIcon?.SetWorking(snapshot.Jobs.Count > 0);
                    if (shutdownItem is not null)
                    {
                        shutdownItem.Text = snapshot.ShutdownArmed ? "Cancel shutdown" : "Shut down when work is complete";
                        shutdownItem.Enabled = snapshot.ShutdownArmed
                            ? snapshot.ShutdownCanCancel : snapshot.State is "Connected" or "Working" or "Unreachable";
                    }
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    trayIcon?.SetWorking(false);
                    if (shutdownItem is not null) shutdownItem.Enabled = false;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), activityLifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ShowSetup()
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        var window = new Window { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Resources/BrandMark.png")), Title = "Pair Optimisarr Sidecar", Width = 410, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize, Content = panel };
        panel.Children.Add(new TextBlock { Text = "Connect this PC", FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Create a pairing code in Optimisarr → Settings → Workers.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16) });
        panel.Children.Add(new TextBlock { Text = "Server address" });
        var address = new TextBox { Margin = new Thickness(0, 5, 0, 12), Padding = new Thickness(8) };
        panel.Children.Add(address);
        panel.Children.Add(new TextBlock { Text = "Pairing code" });
        var code = new PasswordBox { Margin = new Thickness(0, 5, 0, 12), Padding = new Thickness(8) };
        panel.Children.Add(code);
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        var pair = new Button { Content = "Pair & start worker", Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (TryFindResource("AccentButtonStyle") is Style accent) pair.Style = accent;
        panel.Children.Add(pair);
        panel.Children.Add(message);
        var cancel = new CancellationTokenSource();
        window.Closed += (_, _) => { cancel.Cancel(); Shutdown(); };
        pair.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(address.Text) || string.IsNullOrWhiteSpace(code.Password))
            { message.Text = "Enter both the server address and pairing code."; return; }
            pair.IsEnabled = false;
            message.Text = "Checking capabilities and pairing…";
            try
            {
                using var service = new ServiceController("OptimisarrSidecar");
                if (service.Status != ServiceControllerStatus.Stopped)
                { message.Text = "The worker is already running. Stop it after its current job finishes before changing its pairing."; return; }
                await Program.PairForTrayAsync(address.Text.Trim(), code.Password.Trim(), cancel.Token);
                code.Clear();
                await StartWorkerAsync();
                message.Text = "Paired. The worker is running; open the tray to see its activity.";
            }
            catch (Exception e) { message.Text = "Could not complete setup: " + e.Message; }
            finally { pair.IsEnabled = true; }
        };
        window.Show();
        address.Focus();
    }

    private static string SidecarProgramData() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Optimisarr", "Sidecar");

    private async Task ShowSettingsAsync(bool shutdownOnClose = true)
    {
        MonitorSnapshot? initial = null;
        try
        {
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            initial = await MonitorClient.RequestAsync(MonitorProtocol.Read, readTimeout.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException) { }

        var programData = SidecarProgramData();
        var (fileWork, workReadProblem) = WindowsWorkLocationFile.Read(Path.Combine(programData, WorkLocation.OverrideFileName));
        var resolvedWork = WorkLocation.Resolve(fileWork,
            Environment.GetEnvironmentVariable(WorkLocation.EnvironmentVariable, EnvironmentVariableTarget.Machine), workReadProblem);
        var (fileConcurrency, concurrencyReadProblem) = WindowsConcurrencyFile.Read(Path.Combine(programData, SidecarConcurrency.OverrideFileName));
        var resolvedConcurrency = SidecarConcurrency.Resolve(fileConcurrency,
            Environment.GetEnvironmentVariable(SidecarConcurrency.Variable, EnvironmentVariableTarget.Machine), concurrencyReadProblem);

        var currentWork = initial?.WorkLocation ?? resolvedWork.Path ?? fileWork?.Trim() ?? WorkLocation.DefaultPath;
        var currentJobs = initial?.MaxConcurrency ?? resolvedConcurrency.Jobs;

        var panel = new StackPanel { Margin = new Thickness(24) };
        var window = new Window
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Resources/BrandMark.png")),
            Title = "Work folder & jobs",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Content = panel,
        };

        panel.Children.Add(new TextBlock { Text = "Work folder & jobs", FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Where job sources and candidates are written, and how many jobs run at once. Saving restarts the worker (any running job hands back safely; originals are untouched).",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 14),
        });

        panel.Children.Add(new TextBlock { Text = "Work folder (local NTFS drive or RAM drive folder)" });
        var workRow = new Grid { Margin = new Thickness(0, 5, 0, 12) };
        workRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var workBox = new TextBox { Text = currentWork, Padding = new Thickness(8) };
        Grid.SetColumn(workBox, 0);
        var browse = new Button { Content = "Browse…", Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(browse, 1);
        browse.Click += (_, _) =>
        {
            using var dialog = new Forms.FolderBrowserDialog
            {
                Description = "Choose where jobs download and encode",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(workBox.Text.Trim()) ? workBox.Text.Trim() : WorkLocation.DefaultPath,
            };
            if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                workBox.Text = dialog.SelectedPath;
        };
        workRow.Children.Add(workBox);
        workRow.Children.Add(browse);
        panel.Children.Add(workRow);

        panel.Children.Add(new TextBlock { Text = "Jobs at once (1 to 4)" });
        var concurrencyBox = new ComboBox { Margin = new Thickness(0, 5, 0, 12) };
        for (var i = 1; i <= SidecarConcurrency.Maximum; i++) concurrencyBox.Items.Add(i);
        concurrencyBox.SelectedIndex = Math.Clamp(currentJobs - 1, 0, SidecarConcurrency.Maximum - 1);
        panel.Children.Add(concurrencyBox);

        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        if (!string.IsNullOrWhiteSpace(initial?.WorkLocationProblem))
            message.Text = "Current worker notice: " + initial.WorkLocationProblem;
        else if (!string.IsNullOrWhiteSpace(initial?.ConcurrencyProblem))
            message.Text = "Current worker notice: " + initial.ConcurrencyProblem;

        var apply = new Button { Content = "Save & restart worker", Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (TryFindResource("AccentButtonStyle") is Style accent) apply.Style = accent;
        panel.Children.Add(apply);
        panel.Children.Add(message);

        var cancel = new CancellationTokenSource();
        window.Closed += (_, _) => { cancel.Cancel(); if (shutdownOnClose) Shutdown(); };

        apply.Click += async (_, _) =>
        {
            var target = workBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                message.Text = "Enter a work folder path, such as D:\\OptimisarrWork.";
                return;
            }
            if (WorkLocation.PathProblem(target) is { } problem)
            {
                message.Text = problem;
                return;
            }
            var chosenJobs = concurrencyBox.SelectedItem is int count ? count : 1;
            apply.IsEnabled = false;
            browse.IsEnabled = false;
            message.Text = "Saving settings and restarting the worker…";
            try
            {
                await Task.Run(() =>
                {
                    WindowsSidecarSettingsFile.WriteSettings(programData, target, chosenJobs);
                    RestartWorker();
                }, cancel.Token);

                message.Text = "Checking what the restarted worker accepted…";
                var after = await WaitForMonitorSnapshotAsync(cancel.Token);
                var outcome = SettingsApplyFeedback.Evaluate(after, target, chosenJobs);
                message.Text = outcome.Message;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                message.Text = "Could not apply settings: " + error.Message;
            }
            finally
            {
                apply.IsEnabled = true;
                browse.IsEnabled = true;
            }
        };

        window.Show();
        workBox.Focus();
    }

    private static void RestartWorker()
    {
        using var service = new ServiceController("OptimisarrSidecar");
        if (service.Status != ServiceControllerStatus.Stopped && service.Status != ServiceControllerStatus.StopPending)
        {
            service.Stop();
        }
        if (service.Status != ServiceControllerStatus.Stopped)
        {
            service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(25));
        }
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(25));
    }

    private static async Task<MonitorSnapshot?> WaitForMonitorSnapshotAsync(CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTimeOffset.UtcNow < deadline && !token.IsCancellationRequested)
        {
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt.CancelAfter(TimeSpan.FromSeconds(2));
                return await MonitorClient.RequestAsync(MonitorProtocol.Read, attempt.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                if (token.IsCancellationRequested) return null;
                await Task.Delay(TimeSpan.FromMilliseconds(400), token);
            }
        }
        return null;
    }

    private static Task StartWorkerAsync() => Task.Run(() =>
    {
        using var service = new ServiceController("OptimisarrSidecar");
        if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
    });

}
