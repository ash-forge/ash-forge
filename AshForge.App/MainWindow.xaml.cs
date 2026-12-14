// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using AshForge.Core;

namespace AshForge.App;

public partial class MainWindow : Window
{
    private readonly ForgeOrchestrator _orchestrator = new();
    private AshForgeApiServer? _webHub;
    private readonly DispatcherTimer _pollTimer;
    private readonly Dictionary<string, ComboBox> _modeCombos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBox> _portBoxes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ForgeAppStatusView> _latestStatuses = [];
    private OrchestratorSelfUpdateStatus? _selfUpdate;
    private bool _refreshBusy;

    // Taskbar-safe frameless maximize interop
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource src)
                src.AddHook(WndProc);
        };
        Closing += async (_, _) =>
        {
            _pollTimer?.Stop();
            if (_webHub != null) await _webHub.DisposeAsync();
            _orchestrator.Dispose();
        };

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pollTimer.Tick += async (_, _) => await RefreshStatusesAsync(forceReleases: false);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            IntPtr mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero)
            {
                MONITORINFO mi = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(mon, ref mi))
                {
                    MINMAXINFO mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    mmi.ptMaxPosition.X = Math.Abs(mi.rcWork.Left - mi.rcMonitor.Left);
                    mmi.ptMaxPosition.Y = Math.Abs(mi.rcWork.Top - mi.rcMonitor.Top);
                    mmi.ptMaxSize.X = Math.Abs(mi.rcWork.Right - mi.rcWork.Left);
                    mmi.ptMaxSize.Y = Math.Abs(mi.rcWork.Bottom - mi.rcWork.Top);
                    Marshal.StructureToPtr(mmi, lParam, true);
                }
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var work = SystemParameters.WorkArea;
        if (Width > work.Width - 24) Width = Math.Max(MinWidth, work.Width - 24);
        if (Height > work.Height - 24) Height = Math.Max(MinHeight, work.Height - 24);
        Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
        Top = work.Top + Math.Max(0, (work.Height - Height) / 2);

        SelectNav("catalog");
        PopulateLogCombo();
        StartEmbeddedWebHub();

        // Render local catalog immediately (instant startup, zero UI freeze), then hydrate releases async
        RenderStudioCards(BuildOfflineSnapshot());
        await RefreshStatusesAsync(forceReleases: false);
        _pollTimer.Start();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            OuterFrame.CornerRadius = new CornerRadius(0);
            OuterFrame.BorderThickness = new Thickness(0);
            BtnMaxRestore.Content = "❐";
        }
        else
        {
            OuterFrame.CornerRadius = new CornerRadius(10);
            OuterFrame.BorderThickness = new Thickness(1);
            BtnMaxRestore.Content = "☐";
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaxRestoreClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            SelectNav(tag);
    }

    private void SelectNav(string key)
    {
        PanelCatalog.Visibility = key == "catalog" ? Visibility.Visible : Visibility.Collapsed;
        PanelUpdates.Visibility = key == "updates" ? Visibility.Visible : Visibility.Collapsed;
        PanelLogs.Visibility = key == "logs" ? Visibility.Visible : Visibility.Collapsed;

        SetNavActive(NavCatalog, key == "catalog");
        SetNavActive(NavUpdates, key == "updates");
        SetNavActive(NavLogs, key == "logs");

        if (key == "logs") RefreshSelectedLogs();
    }

    private static void SetNavActive(Button btn, bool active)
    {
        btn.Background = active ? new SolidColorBrush(Color.FromRgb(27, 23, 51)) : Brushes.Transparent;
        btn.BorderBrush = active ? new SolidColorBrush(Color.FromRgb(139, 92, 246)) : Brushes.Transparent;
        btn.Foreground = active ? new SolidColorBrush(Color.FromRgb(248, 250, 252)) : new SolidColorBrush(Color.FromRgb(148, 163, 184));
    }

    private void StartEmbeddedWebHub()
    {
        try
        {
            _webHub = new AshForgeApiServer(_orchestrator, "127.0.0.1", 18900);
            _webHub.Start();
        }
        catch
        {
            try
            {
                _webHub = new AshForgeApiServer(_orchestrator, "127.0.0.1", 0);
                _webHub.Start();
            }
            catch (Exception ex)
            {
                HubStatusText.Text = $"Web Hub error: {ex.Message}";
                HubStatusText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
                return;
            }
        }

        string url = $"http://{_webHub.BindAddress}:{_webHub.Port}/";
        HubStatusText.Text = $"Web Hub: {url}";
        CliSnippetsBox.Text =
            $"# Check all Forge studios & GitHub updates\n" +
            $"ash-forge check-updates\n\n" +
            $"# Download, SHA-256 verify, and install Vocal Forge\n" +
            $"ash-forge install vocal-forge\n\n" +
            $"# Launch in Desktop, Web, or Both modes\n" +
            $"ash-forge launch vocal-forge --mode both --port 18940\n\n" +
            $"# Run headless Web Hub on localhost or Mesh VPN\n" +
            $"ash-forge serve --host 127.0.0.1 --port {_webHub.Port}";
    }

    private void OnOpenWebHubClick(object sender, RoutedEventArgs e)
    {
        if (_webHub == null) return;
        string url = $"http://{_webHub.BindAddress}:{_webHub.Port}/";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private IReadOnlyList<ForgeAppStatusView> BuildOfflineSnapshot()
    {
        var list = new List<ForgeAppStatusView>();
        foreach (var app in _orchestrator.Manifests.Current.Apps)
        {
            var inst = _orchestrator.Installer.GetInstalled(app.Id);
            int port = inst?.CustomWebPort is >= 1024 ? inst.CustomWebPort : app.DefaultWebPort;
            list.Add(new ForgeAppStatusView(
                app, inst != null, inst, null, false, app.LatestVersionHint, null, 0,
                new AppRuntimeStatus(app.Id, false, null, false, null, null, false, null, null),
                $"http://127.0.0.1:{port}/"));
        }
        return list;
    }

    private async Task RefreshStatusesAsync(bool forceReleases)
    {
        if (_refreshBusy) return;
        _refreshBusy = true;
        try
        {
            var statuses = await Task.Run(() => _orchestrator.GetAllStatusesAsync(forceReleases));
            var selfUpd = await Task.Run(() => _orchestrator.GetSelfUpdateStatusAsync(forceReleases));
            _latestStatuses = statuses;
            _selfUpdate = selfUpd;
            RenderStudioCards(statuses);
            PopulateLogCombo();
            UpdateTelemetry(statuses, selfUpd);
            UpdateUpdatesReport(statuses, selfUpd);
            UpdateSelfUpdateBanner(selfUpd);
            UpdateGlobalProgressBanner();
            if (PanelLogs.Visibility == Visibility.Visible) RefreshSelectedLogs();
        }
        catch { }
        finally { _refreshBusy = false; }
    }

    private void UpdateSelfUpdateBanner(OrchestratorSelfUpdateStatus selfUpd)
    {
        if (selfUpd.UpdateAvailable)
        {
            SelfUpdateBanner.Visibility = Visibility.Visible;
            SelfUpdateTitleText.Text = $"Ash Forge {selfUpd.CurrentVersion} → {selfUpd.LatestVersion} Update Available";
            SelfUpdateNotesText.Text = string.IsNullOrWhiteSpace(selfUpd.Notes)
                ? "A newer Ash Forge Orchestrator release is published on GitHub."
                : selfUpd.Notes;
        }
        else
        {
            SelfUpdateBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void OnOpenSelfUpdateClick(object sender, RoutedEventArgs e)
    {
        string url = _selfUpdate?.SetupDownloadUrl ?? _selfUpdate?.ReleaseUrl ?? $"https://github.com/{ForgeCatalog.OrchestratorRepo}/releases/latest";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void UpdateTelemetry(IReadOnlyList<ForgeAppStatusView> statuses, OrchestratorSelfUpdateStatus? selfUpd = null)
    {
        int installed = statuses.Count(s => s.IsInstalled);
        int running = statuses.Count(s => s.Runtime.DesktopRunning || s.Runtime.WebRunning);
        int updates = statuses.Count(s => s.UpdateAvailable);

        SummaryBadgeText.Text = $"{statuses.Count} Studios · {installed} Installed · {running} Running" + (updates > 0 ? $" · {updates} Update(s)" : "");
        string src = selfUpd?.ManifestSource ?? _orchestrator.Manifests.Current.Source;
        if (src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) src = src["https://".Length..];
        TelemetryText.Text = $"Catalog: {src}\nInstalled: {installed}/{statuses.Count}\nRunning: {running}\nUpdates Ready: {updates}";
    }

    private void UpdateUpdatesReport(IReadOnlyList<ForgeAppStatusView> statuses, OrchestratorSelfUpdateStatus? selfUpd = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Ash Forge Update Manager — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Catalog Manifest: {selfUpd?.ManifestSource ?? _orchestrator.Manifests.Current.Source}");
        sb.AppendLine($"Orchestrator    : v{ForgeCatalog.OrchestratorVersion} (Latest: {selfUpd?.LatestVersion ?? "v" + ForgeCatalog.OrchestratorVersion})");
        sb.AppendLine($"Managed Root    : {_orchestrator.Installer.RootDir}");
        sb.AppendLine(new string('=', 78));
        foreach (var s in statuses)
        {
            string instVer = s.IsInstalled ? $"{s.Installed!.InstalledVersion}{(s.Installed.IsLinkedLocal ? " (linked local)" : "")}" : "(not installed)";
            string latest = s.LatestVersion ?? "(no GitHub release yet — Link Local available)";
            string state = s.UpdateAvailable ? "UPDATE AVAILABLE" : (s.IsInstalled ? "UP TO DATE" : "AVAILABLE");
            sb.AppendLine($"{s.App.Name,-18} | Installed: {instVer,-18} | Latest: {latest,-14} | {state}");
            if (s.Installed != null)
            {
                sb.AppendLine($"   Path: {s.Installed.InstallDir}");
                if (!string.IsNullOrWhiteSpace(s.Installed.AssetSha256))
                    sb.AppendLine($"   SHA-256: {s.Installed.AssetSha256} ({(s.Installed.Sha256Verified ? "VERIFIED" : "computed")})");
            }
            sb.AppendLine();
        }
        UpdatesReportBox.Text = sb.ToString();
    }

    private void UpdateGlobalProgressBanner()
    {
        var runningJob = _orchestrator.ListJobs().FirstOrDefault(j => j.Status == "running");
        if (runningJob != null)
        {
            GlobalProgressBanner.Visibility = Visibility.Visible;
            GlobalProgressLabel.Text = $"[{runningJob.AppId}] {runningJob.Message} ({runningJob.ProgressPercent:F0}%)";
            GlobalProgressBar.Value = runningJob.ProgressPercent;
        }
        else
        {
            GlobalProgressBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderStudioCards(IReadOnlyList<ForgeAppStatusView> statuses)
    {
        // Preserve any unsaved mode/port selections
        var savedModes = _modeCombos.ToDictionary(kv => kv.Key, kv => (kv.Value.SelectedItem as ComboBoxItem)?.Tag as string, StringComparer.OrdinalIgnoreCase);
        var savedPorts = _portBoxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text, StringComparer.OrdinalIgnoreCase);

        StudioCardsGrid.Children.Clear();
        _modeCombos.Clear();
        _portBoxes.Clear();

        foreach (var s in statuses)
        {
            var app = s.App;
            var inst = s.Installed;
            var rt = s.Runtime;
            bool isRunning = rt.DesktopRunning || rt.WebRunning;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(16, 18, 30)),
                BorderBrush = new SolidColorBrush(isRunning ? Color.FromRgb(16, 185, 129) : Color.FromRgb(36, 41, 66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(15),
                Margin = new Thickness(0, 0, 12, 12)
            };

            var stack = new StackPanel();

            // Header row: Accent Icon Badge + Title + Status pill
            var hdr = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8) };
            var leftTitle = new StackPanel { Orientation = Orientation.Horizontal };
            Color accent = (Color)ColorConverter.ConvertFromString(app.AccentHex);
            var iconBadge = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = app.Icon,
                    FontSize = 17,
                    Foreground = new SolidColorBrush(accent),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            leftTitle.Children.Add(iconBadge);
            var nameCol = new StackPanel();
            nameCol.Children.Add(new TextBlock { Text = app.Name, FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
            nameCol.Children.Add(new TextBlock { Text = app.Tagline, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)) });
            leftTitle.Children.Add(nameCol);
            DockPanel.SetDock(leftTitle, Dock.Left);
            hdr.Children.Add(leftTitle);

            string pillText = s.IsInstalled
                ? (s.UpdateAvailable ? $"Update → {s.LatestVersion}" : $"Installed {inst!.InstalledVersion}")
                : (s.LatestVersion != null ? $"Release {s.LatestVersion}" : "Link Local");
            Color pillBg = s.IsInstalled ? (s.UpdateAvailable ? Color.FromRgb(58, 40, 10) : Color.FromRgb(16, 58, 46)) : Color.FromRgb(22, 34, 56);
            Color pillFg = s.IsInstalled ? (s.UpdateAvailable ? Color.FromRgb(252, 211, 77) : Color.FromRgb(110, 231, 183)) : Color.FromRgb(103, 232, 249);
            var pill = new Border
            {
                Background = new SolidColorBrush(pillBg),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = pillText, FontSize = 10.5, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(pillFg) }
            };
            DockPanel.SetDock(pill, Dock.Right);
            hdr.Children.Add(pill);
            stack.Children.Add(hdr);

            // Description
            stack.Children.Add(new TextBlock
            {
                Text = app.Description,
                FontSize = 11.8,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // Runtime / Install path line
            string metaLine = isRunning
                ? $"● RUNNING ({(rt.DesktopRunning && rt.WebRunning ? "Desktop + Web" : rt.DesktopRunning ? $"Desktop PID {rt.DesktopPid}" : $"Web {rt.WebUrl}")})"
                : (inst != null ? $"Installed: {inst.InstallDir}" : $"Repo: github.com/{app.GitHubRepo} · {app.License}");
            stack.Children.Add(new TextBlock
            {
                Text = metaLine,
                FontSize = 10.8,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(isRunning ? Color.FromRgb(52, 211, 153) : Color.FromRgb(100, 116, 139)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // Mode & Port row
            var ctrlBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(22, 25, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(38, 43, 68)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var ctrlStack = new StackPanel();

            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            modeRow.Children.Add(new TextBlock { Text = "Mode:", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

            var modeCombo = new ComboBox { Width = 152, FontSize = 11.5, Margin = new Thickness(0, 0, 10, 0) };
            modeCombo.Items.Add(new ComboBoxItem { Content = "Desktop (WPF)", Tag = "Desktop" });
            if (app.SupportsWeb)
            {
                modeCombo.Items.Add(new ComboBoxItem { Content = "Web Studio", Tag = "Web" });
                modeCombo.Items.Add(new ComboBoxItem { Content = "Both (Desktop + Web)", Tag = "Both" });
            }
            string desiredMode = savedModes.TryGetValue(app.Id, out var sm) && !string.IsNullOrEmpty(sm)
                ? sm
                : (inst?.PreferredMode.ToString() ?? "Desktop");
            modeCombo.SelectedIndex = 0;
            for (int i = 0; i < modeCombo.Items.Count; i++)
                if (((modeCombo.Items[i] as ComboBoxItem)?.Tag as string) == desiredMode) { modeCombo.SelectedIndex = i; break; }
            _modeCombos[app.Id] = modeCombo;
            modeRow.Children.Add(modeCombo);

            if (app.SupportsWeb)
            {
                modeRow.Children.Add(new TextBlock { Text = "Port:", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                string portText = savedPorts.TryGetValue(app.Id, out var sp) && !string.IsNullOrWhiteSpace(sp)
                    ? sp
                    : (inst?.CustomWebPort is >= 1024 ? inst.CustomWebPort : app.DefaultWebPort).ToString();
                var portBox = new TextBox { Width = 68, FontSize = 11.5, Text = portText };
                _portBoxes[app.Id] = portBox;
                modeRow.Children.Add(portBox);
            }
            ctrlStack.Children.Add(modeRow);

            // Action Buttons
            var btnRow = new WrapPanel();
            string appId = app.Id;
            if (s.IsInstalled)
            {
                var btnLaunch = new Button { Content = "▶ Launch", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 7, 4) };
                btnLaunch.Click += async (_, _) => await LaunchAppAsync(appId);
                btnRow.Children.Add(btnLaunch);

                if (isRunning)
                {
                    var btnStop = new Button { Content = "■ Stop", Style = (Style)FindResource("DangerBtn"), Margin = new Thickness(0, 0, 7, 4) };
                    btnStop.Click += async (_, _) => { _orchestrator.Stop(appId); await RefreshStatusesAsync(false); };
                    btnRow.Children.Add(btnStop);
                }

                if (rt.WebRunning && !string.IsNullOrWhiteSpace(rt.WebUrl))
                {
                    string openUrl = rt.WebUrl;
                    var btnOpen = new Button { Content = "🌐 Web UI ↗", Style = (Style)FindResource("EmeraldBtn"), Margin = new Thickness(0, 0, 7, 4) };
                    btnOpen.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(openUrl) { UseShellExecute = true }); } catch { } };
                    btnRow.Children.Add(btnOpen);
                }

                if (s.UpdateAvailable)
                {
                    var btnUpd = new Button { Content = $"⬆ Update {s.LatestVersion}", Style = (Style)FindResource("EmeraldBtn"), Margin = new Thickness(0, 0, 7, 4) };
                    btnUpd.Click += async (_, _) => await InstallOrUpdateAppAsync(appId);
                    btnRow.Children.Add(btnUpd);
                }

                var btnUninst = new Button { Content = "Uninstall", Margin = new Thickness(0, 0, 7, 4) };
                btnUninst.Click += async (_, _) =>
                {
                    if (MessageBox.Show($"Uninstall / unlink {app.Name}?", "Confirm Uninstall", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        _orchestrator.Installer.Uninstall(appId, () => _orchestrator.Stop(appId));
                        await RefreshStatusesAsync(false);
                    }
                };
                btnRow.Children.Add(btnUninst);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(s.LatestVersion))
                {
                    var btnInst = new Button { Content = $"⬇ Install {s.LatestVersion}", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 7, 4) };
                    btnInst.Click += async (_, _) => await InstallOrUpdateAppAsync(appId);
                    btnRow.Children.Add(btnInst);
                }

                var btnLink = new Button { Content = "📁 Link Local Folder", Margin = new Thickness(0, 0, 7, 4) };
                btnLink.Click += async (_, _) => await LinkLocalAppAsync(app);
                btnRow.Children.Add(btnLink);
            }

            ctrlStack.Children.Add(btnRow);
            ctrlBox.Child = ctrlStack;
            stack.Children.Add(ctrlBox);

            card.Child = stack;
            StudioCardsGrid.Children.Add(card);
        }
    }

    private async Task LaunchAppAsync(string appId)
    {
        try
        {
            string modeStr = (_modeCombos.TryGetValue(appId, out var cb) ? (cb.SelectedItem as ComboBoxItem)?.Tag as string : null) ?? "Desktop";
            var mode = Enum.TryParse<ForgeLaunchMode>(modeStr, true, out var parsed) ? parsed : ForgeLaunchMode.Desktop;
            int? port = _portBoxes.TryGetValue(appId, out var pb) && int.TryParse(pb.Text.Trim(), out int pv) ? pv : null;

            await Task.Run(() => _orchestrator.Launch(appId, mode, port));
            await RefreshStatusesAsync(false);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Launch failed for {appId}:\n\n{ex.Message}", "Ash Forge", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task InstallOrUpdateAppAsync(string appId)
    {
        _orchestrator.StartInstallOrUpdateJob(appId);
        UpdateGlobalProgressBanner();
        await RefreshStatusesAsync(false);
    }

    private async Task LinkLocalAppAsync(ForgeAppDefinition app)
    {
        var dlg = new OpenFolderDialog { Title = $"Select local build folder for {app.Name} (e.g. dist\\win-x64)" };
        if (dlg.ShowDialog() != true) return;
        var res = _orchestrator.Installer.LinkLocalDirectory(app, dlg.FolderName);
        if (!res.Success)
            MessageBox.Show(res.Message, "Link Local Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        await RefreshStatusesAsync(false);
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => await RefreshStatusesAsync(forceReleases: true);

    private async void OnUpdateAllClick(object sender, RoutedEventArgs e)
    {
        await RefreshStatusesAsync(forceReleases: true);
        int started = 0;
        foreach (var s in _latestStatuses.Where(x => x.UpdateAvailable))
        {
            _orchestrator.StartInstallOrUpdateJob(s.App.Id);
            started++;
        }
        if (started == 0)
            MessageBox.Show("All installed Ash Forge studios are already up to date!", "Update Manager", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            UpdateGlobalProgressBanner();
    }

    private async void OnStopAllClick(object sender, RoutedEventArgs e)
    {
        _orchestrator.StopAll();
        await RefreshStatusesAsync(false);
    }

    private void OnOpenRootFolderClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_orchestrator.Installer.RootDir) { UseShellExecute = true }); } catch { }
    }

    private void OnInspectCatalogGitHubClick(object sender, RoutedEventArgs e)
    {
        string url = _orchestrator.Manifests.Current.CatalogUrl;
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = CatalogManifestClient.GitHubBrowseUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void PopulateLogCombo()
    {
        string? prev = (LogAppCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        LogAppCombo.Items.Clear();
        foreach (var app in _orchestrator.Manifests.Current.Apps)
            LogAppCombo.Items.Add(new ComboBoxItem { Content = $"{app.Icon} {app.Name}", Tag = app.Id });
        if (LogAppCombo.Items.Count > 0)
        {
            int idx = 0;
            if (!string.IsNullOrEmpty(prev))
                for (int i = 0; i < LogAppCombo.Items.Count; i++)
                    if (((LogAppCombo.Items[i] as ComboBoxItem)?.Tag as string) == prev) { idx = i; break; }
            LogAppCombo.SelectedIndex = idx;
        }
    }

    private void OnLogAppSelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelectedLogs();
    private void OnRefreshLogsClick(object sender, RoutedEventArgs e) => RefreshSelectedLogs();

    private void RefreshSelectedLogs()
    {
        if (LogAppCombo == null || ProcessLogBox == null) return;
        string? appId = (LogAppCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (string.IsNullOrWhiteSpace(appId)) return;
        var lines = _orchestrator.GetLogs(appId);
        ProcessLogBox.Text = lines.Count > 0
            ? string.Join(Environment.NewLine, lines)
            : $"(No runtime output yet for {appId}. Launch it in Web or Both mode to stream logs.)";
    }
}
