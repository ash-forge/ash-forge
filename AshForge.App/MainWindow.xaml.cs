// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    private BuilderGuideManifest _guides = BuilderGuideClient.LoadEmbeddedDefault();
    private HardwareProfile? _hardware;
    private IReadOnlyDictionary<string, TrackReadinessReport> _readiness = new Dictionary<string, TrackReadinessReport>();
    private Dictionary<string, List<string>> _completedSteps = new(StringComparer.OrdinalIgnoreCase);
    private string _selectedGuideTrackId = "vocal-forge";
    private HavenConnectionStatus? _havenStatus;
    private IReadOnlyList<ForgedWeightArtifact> _forgedWeights = [];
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

        var offlineSnap = BuildOfflineSnapshot();
        _latestStatuses = offlineSnap;
        _completedSteps = _orchestrator.Installer.GetCompletedGuideSteps();

        // First-time users with 0 studios installed land right on Start Here; returning builders land on Catalog
        SelectNav(offlineSnap.Any(s => s.IsInstalled) ? "catalog" : "guide");
        PopulateLogCombo();
        StartEmbeddedWebHub();

        // Render local catalog & embedded guide immediately (instant startup, zero UI freeze), then hydrate async
        RenderStudioCards(offlineSnap);
        RenderGuidePanel();
        _ = LoadGuidesAndHardwareAsync(forceRefresh: false);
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
        PanelGuide.Visibility = key == "guide" ? Visibility.Visible : Visibility.Collapsed;
        PanelCatalog.Visibility = key == "catalog" ? Visibility.Visible : Visibility.Collapsed;
        PanelWeights.Visibility = key == "weights" ? Visibility.Visible : Visibility.Collapsed;
        PanelUpdates.Visibility = key == "updates" ? Visibility.Visible : Visibility.Collapsed;
        PanelLogs.Visibility = key == "logs" ? Visibility.Visible : Visibility.Collapsed;

        SetNavActive(NavGuide, key == "guide");
        SetNavActive(NavCatalog, key == "catalog");
        SetNavActive(NavWeights, key == "weights");
        SetNavActive(NavUpdates, key == "updates");
        SetNavActive(NavLogs, key == "logs");

        if (key == "guide") RenderGuidePanel();
        if (key == "weights") _ = RefreshWeightsAndHavenAsync();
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
            $"# Check your PC hardware readiness & view first-time builder guides\n" +
            $"ash-forge doctor\n" +
            $"ash-forge guide vocal-forge\n\n" +
            $"# Inspect forged .gguf/.safetensors weights & deploy straight into Haven\n" +
            $"ash-forge weights\n" +
            $"ash-forge deploy my_voice_q8_0.gguf --type voice\n\n" +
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
            if (PanelGuide.Visibility == Visibility.Visible) RenderGuidePanel();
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
            string label = $"[{runningJob.AppId}] {runningJob.Message} ({runningJob.ProgressPercent:F0}%)";
            GlobalProgressBanner.Visibility = Visibility.Visible;
            GlobalProgressLabel.Text = label;
            GlobalProgressBar.Value = runningJob.ProgressPercent;

            GuideProgressBanner.Visibility = Visibility.Visible;
            GuideProgressLabel.Text = label;
            GuideProgressBar.Value = runningJob.ProgressPercent;
        }
        else
        {
            GlobalProgressBanner.Visibility = Visibility.Collapsed;
            GuideProgressBanner.Visibility = Visibility.Collapsed;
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

            bool isComingSoon = app.Status.Equals("coming-soon", StringComparison.OrdinalIgnoreCase);
            string pillText = isComingSoon && !s.IsInstalled
                ? "Roadmap · Coming Soon"
                : s.IsInstalled
                    ? (s.UpdateAvailable ? $"Update → {s.LatestVersion}" : $"Installed {inst!.InstalledVersion}")
                    : (s.LatestVersion != null ? $"Release {s.LatestVersion}" : "Link Local");
            Color pillBg = isComingSoon && !s.IsInstalled
                ? Color.FromRgb(54, 34, 18)
                : s.IsInstalled
                    ? (s.UpdateAvailable ? Color.FromRgb(58, 40, 10) : Color.FromRgb(16, 58, 46))
                    : Color.FromRgb(22, 34, 56);
            Color pillFg = isComingSoon && !s.IsInstalled
                ? Color.FromRgb(252, 211, 77)
                : s.IsInstalled
                    ? (s.UpdateAvailable ? Color.FromRgb(252, 211, 77) : Color.FromRgb(110, 231, 183))
                    : Color.FromRgb(103, 232, 249);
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
                : (inst != null
                    ? $"Installed: {inst.InstallDir}"
                    : isComingSoon
                        ? $"Planned Repo: github.com/{app.GitHubRepo} · {app.License} · Roadmap"
                        : $"Repo: github.com/{app.GitHubRepo} · {app.License}");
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
                if (!isComingSoon)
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
                else
                {
                    var btnRoadmap = new Button { Content = "🗺 View Roadmap ↗", Margin = new Thickness(0, 0, 7, 4) };
                    btnRoadmap.Click += (_, _) =>
                    {
                        try { Process.Start(new ProcessStartInfo("https://github.com/ash-forge/ash-forge/blob/main/ROADMAP.md") { UseShellExecute = true }); } catch { }
                    };
                    btnRow.Children.Add(btnRoadmap);

                    var btnLink = new Button { Content = "📁 Link Dev Build", Margin = new Thickness(0, 0, 7, 4) };
                    btnLink.Click += async (_, _) => await LinkLocalAppAsync(app);
                    btnRow.Children.Add(btnLink);
                }
            }

            if (_guides.Tracks.Any(t => t.StudioId.Equals(appId, StringComparison.OrdinalIgnoreCase)))
            {
                var btnGuide = new Button { Content = "📖 Guide", Margin = new Thickness(0, 0, 7, 4) };
                btnGuide.Click += (_, _) =>
                {
                    _selectedGuideTrackId = appId;
                    SelectNav("guide");
                };
                btnRow.Children.Add(btnGuide);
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

    private void OnInspectGuidesGitHubClick(object sender, RoutedEventArgs e)
    {
        string url = _guides.GuidesUrl;
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = BuilderGuideClient.GitHubBrowseUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private async void OnRefreshHardwareClick(object sender, RoutedEventArgs e)
    {
        HardwareSpecsPill.Text = "Re-scanning hardware...";
        await LoadGuidesAndHardwareAsync(forceRefresh: true);
    }

    private async Task LoadGuidesAndHardwareAsync(bool forceRefresh)
    {
        try
        {
            var guidesTask = Task.Run(() => _orchestrator.Guides.GetGuidesAsync(forceRefresh));
            var hwTask = Task.Run(() => _orchestrator.GetHardwareProfile(forceRefresh));
            await Task.WhenAll(guidesTask, hwTask);

            _guides = guidesTask.Result;
            _hardware = hwTask.Result;
            _readiness = _orchestrator.EvaluateTrackReadiness(_guides, false);
            _completedSteps = _orchestrator.Installer.GetCompletedGuideSteps();

            if (!_guides.Tracks.Any(t => t.Id.Equals(_selectedGuideTrackId, StringComparison.OrdinalIgnoreCase)) && _guides.Tracks.Count > 0)
                _selectedGuideTrackId = _guides.Tracks[0].Id;

            RenderGuidePanel();
        }
        catch { }
    }

    private void RenderGuidePanel()
    {
        if (GuideTrackPickerGrid == null || GuideDetailPanel == null || GuideGlossaryGrid == null) return;

        GuideHeadlineText.Text = _guides.Headline;
        GuideIntroText.Text = _guides.Intro;

        if (_hardware != null)
        {
            string gpuShort = _hardware.HasGpu
                ? (_hardware.GpuVramGb > 0 ? $"{_hardware.GpuName} ({_hardware.GpuVramGb:F0} GB)" : _hardware.GpuName)
                : $"CPU {_hardware.SimdLabel}";
            HardwareSpecsPill.Text = $"{_hardware.CpuCores} threads · {_hardware.TotalRamGb:F0} GB RAM · {gpuShort} · {_hardware.FreeDiskGb:F0} GB free";
            HardwareSummaryText.Text = _hardware.FriendlySummary;
        }

        // 1. Track Picker Cards
        GuideTrackPickerGrid.Children.Clear();
        GuideTrackPickerGrid.Columns = Math.Clamp(_guides.Tracks.Count, 1, 4);
        foreach (var track in _guides.Tracks)
        {
            bool selected = track.Id.Equals(_selectedGuideTrackId, StringComparison.OrdinalIgnoreCase);
            Color accent = TryParseColor(track.AccentHex, Color.FromRgb(139, 92, 246));
            int doneCount = _completedSteps.TryGetValue(track.Id, out var doneList) ? doneList.Count : 0;
            int totalSteps = Math.Max(1, track.Steps.Count);
            _readiness.TryGetValue(track.Id, out var rpt);

            var cardBorder = new Border
            {
                Background = new SolidColorBrush(selected ? Color.FromRgb(23, 21, 45) : Color.FromRgb(15, 17, 29)),
                BorderBrush = new SolidColorBrush(selected ? accent : Color.FromRgb(36, 41, 66)),
                BorderThickness = new Thickness(selected ? 1.8 : 1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11, 10, 11, 10),
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var stack = new StackPanel();
            var topRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 5) };
            var iconTxt = new TextBlock { Text = track.Icon, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(iconTxt, Dock.Left);
            topRow.Children.Add(iconTxt);

            var progBadge = new Border
            {
                Background = new SolidColorBrush(doneCount >= totalSteps ? Color.FromRgb(16, 58, 46) : Color.FromRgb(24, 28, 48)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = $"{doneCount}/{totalSteps} steps",
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = new SolidColorBrush(doneCount >= totalSteps ? Color.FromRgb(110, 231, 183) : Color.FromRgb(148, 163, 184))
                }
            };
            DockPanel.SetDock(progBadge, Dock.Right);
            topRow.Children.Add(progBadge);
            stack.Children.Add(topRow);

            stack.Children.Add(new TextBlock
            {
                Text = track.ShortTitle,
                FontSize = 12.8,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock
            {
                Text = rpt?.BadgeText ?? track.Difficulty,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(accent),
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            cardBorder.Child = stack;
            string clickedId = track.Id;
            cardBorder.MouseLeftButtonUp += (_, _) =>
            {
                _selectedGuideTrackId = clickedId;
                RenderGuidePanel();
            };
            GuideTrackPickerGrid.Children.Add(cardBorder);
        }

        // 2. Selected Track Playbook Detail
        GuideDetailPanel.Children.Clear();
        var active = _guides.Tracks.FirstOrDefault(t => t.Id.Equals(_selectedGuideTrackId, StringComparison.OrdinalIgnoreCase))
                  ?? _guides.Tracks.FirstOrDefault();
        if (active != null)
            BuildTrackDetailUI(active);

        // 3. Glossary Grid
        GuideGlossaryGrid.Children.Clear();
        foreach (var g in _guides.Glossary)
        {
            var gCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 17, 29)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(34, 40, 66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 10, 10)
            };
            var gs = new StackPanel();
            gs.Children.Add(new TextBlock { Text = g.Term, FontSize = 12.2, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)), Margin = new Thickness(0, 0, 0, 4) });
            gs.Children.Add(new TextBlock { Text = g.PlainEnglish, FontSize = 11.4, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), TextWrapping = TextWrapping.Wrap });
            gCard.Child = gs;
            GuideGlossaryGrid.Children.Add(gCard);
        }
    }

    private void BuildTrackDetailUI(BuilderTrack track)
    {
        Color accent = TryParseColor(track.AccentHex, Color.FromRgb(139, 92, 246));
        var studioStatus = _latestStatuses.FirstOrDefault(s => s.App.Id.Equals(track.StudioId, StringComparison.OrdinalIgnoreCase));
        bool isInstalled = studioStatus?.IsInstalled ?? (_orchestrator.Installer.GetInstalled(track.StudioId) != null);
        _readiness.TryGetValue(track.Id, out var rpt);
        var doneSet = new HashSet<string>(_completedSteps.TryGetValue(track.Id, out var dl) ? dl : [], StringComparer.OrdinalIgnoreCase);

        // Header Row with Primary Install / Launch CTA
        var hdr = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, MaxWidth = 540 };
        leftTitle.Children.Add(new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = track.Icon, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = track.GoalLabel, FontSize = 16.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{track.Difficulty} · {track.EstimatedTime} · Output: {track.OutputArtifact}",
            FontSize = 11.2,
            Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });
        leftTitle.Children.Add(titleStack);
        DockPanel.SetDock(leftTitle, Dock.Left);
        hdr.Children.Add(leftTitle);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        string studioId = track.StudioId;
        if (isInstalled)
        {
            var btnLaunch = new Button { Content = $"▶ Launch {studioStatus?.App.Name ?? studioId}", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 8, 0) };
            btnLaunch.Click += async (_, _) => await LaunchAppAsync(studioId);
            rightBtns.Children.Add(btnLaunch);
        }
        else
        {
            var btnInstall = new Button { Content = $"⬇ Install {studioStatus?.App.Name ?? studioId} & Start", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 8, 0) };
            btnInstall.Click += async (_, _) => await InstallOrUpdateAppAsync(studioId);
            rightBtns.Children.Add(btnInstall);
        }
        var btnReset = new Button { Content = "↺ Reset Steps" };
        btnReset.Click += (_, _) =>
        {
            _orchestrator.Installer.ResetGuideProgress(track.Id);
            _completedSteps = _orchestrator.Installer.GetCompletedGuideSteps();
            RenderGuidePanel();
        };
        rightBtns.Children.Add(btnReset);
        DockPanel.SetDock(rightBtns, Dock.Right);
        hdr.Children.Add(rightBtns);
        GuideDetailPanel.Children.Add(hdr);

        // Two-Column Overview: What You Build & Starter Preset vs Data Recipe
        var overviewGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 14) };

        // Left: What You'll Build + Safe Starter Preset + Your PC Fit
        var buildCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(20, 23, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 49, 79)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(13),
            Margin = new Thickness(0, 0, 10, 0)
        };
        var bs = new StackPanel();
        bs.Children.Add(new TextBlock { Text = "WHAT YOU'LL ACTUALLY BUILD", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(accent), Margin = new Thickness(0, 0, 0, 5) });
        bs.Children.Add(new TextBlock { Text = track.WhatYouBuild, FontSize = 11.8, Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9) });
        bs.Children.Add(new TextBlock { Text = $"Safe Starter Preset: {track.StarterPreset.Name}", FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183)) });
        bs.Children.Add(new TextBlock { Text = track.StarterPreset.Summary, FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
        if (rpt != null)
        {
            bs.Children.Add(new TextBlock { Text = $"Your PC Fit ({rpt.BadgeText}): {rpt.Advice}", FontSize = 11.2, Foreground = new SolidColorBrush(Color.FromRgb(196, 181, 253)), TextWrapping = TextWrapping.Wrap });
        }
        buildCard.Child = bs;
        overviewGrid.Children.Add(buildCard);

        // Right: Data Recipe
        var dataCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(20, 23, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(42, 49, 79)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(13)
        };
        var ds = new StackPanel();
        ds.Children.Add(new TextBlock { Text = "DATA RECIPE · WHAT TO GATHER", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)), Margin = new Thickness(0, 0, 0, 5) });
        ds.Children.Add(new TextBlock { Text = track.DataRecipe.Headline, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        ds.Children.Add(new TextBlock { Text = $"Formats: {track.DataRecipe.Formats}", FontSize = 11.4, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        ds.Children.Add(new TextBlock { Text = $"Sweet Spot: {track.DataRecipe.SweetSpot}", FontSize = 11.4, Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
        ds.Children.Add(new TextBlock { Text = $"Avoid: {track.DataRecipe.Avoid}", FontSize = 11.3, Foreground = new SolidColorBrush(Color.FromRgb(253, 164, 175)), TextWrapping = TextWrapping.Wrap });
        dataCard.Child = ds;
        overviewGrid.Children.Add(dataCard);

        GuideDetailPanel.Children.Add(overviewGrid);

        // Progress Bar + 5 Interactive Steps
        int done = doneSet.Count;
        int total = Math.Max(1, track.Steps.Count);
        var stepHdr = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        stepHdr.Children.Add(new TextBlock { Text = "5 SIMPLE STEPS FROM ZERO TO PORTABLE WEIGHTS (CHECK OFF AS YOU GO)", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(196, 181, 253)) });
        var pctTxt = new TextBlock { Text = $"{done} / {total} completed ({Math.Round(100.0 * done / total)}%)", FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183)) };
        DockPanel.SetDock(pctTxt, Dock.Right);
        stepHdr.Children.Add(pctTxt);
        GuideDetailPanel.Children.Add(stepHdr);

        GuideDetailPanel.Children.Add(new ProgressBar
        {
            Height = 7, Minimum = 0, Maximum = total, Value = done,
            Background = new SolidColorBrush(Color.FromRgb(9, 11, 19)),
            Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 10)
        });

        foreach (var step in track.Steps)
        {
            bool isChecked = doneSet.Contains(step.Id);
            var stepBox = new Border
            {
                Background = new SolidColorBrush(isChecked ? Color.FromRgb(14, 34, 30) : Color.FromRgb(16, 19, 32)),
                BorderBrush = new SolidColorBrush(isChecked ? Color.FromRgb(16, 185, 129) : Color.FromRgb(36, 42, 68)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var contentStack = new StackPanel();
            contentStack.Children.Add(new TextBlock
            {
                Text = $"Step {step.StepNumber} · {step.Title}",
                FontSize = 12.8,
                FontWeight = FontWeights.Bold,
                Foreground = isChecked ? new SolidColorBrush(Color.FromRgb(110, 231, 183)) : Brushes.White,
                TextWrapping = TextWrapping.Wrap
            });
            contentStack.Children.Add(new TextBlock
            {
                Text = step.Summary,
                FontSize = 11.6,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 4)
            });
            contentStack.Children.Add(new TextBlock
            {
                Text = $"💡 Builder Tip: {step.ProTip}",
                FontSize = 11.1,
                Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)),
                TextWrapping = TextWrapping.Wrap
            });

            var cb = new CheckBox
            {
                IsChecked = isChecked,
                Content = contentStack
            };
            string tId = track.Id;
            string sId = step.Id;
            cb.Checked += (_, _) => OnGuideStepToggled(tId, sId, true);
            cb.Unchecked += (_, _) => OnGuideStepToggled(tId, sId, false);

            stepBox.Child = cb;
            GuideDetailPanel.Children.Add(stepBox);
        }

        // Common Beginner Traps
        if (track.CommonMistakes.Count > 0)
        {
            GuideDetailPanel.Children.Add(new TextBlock
            {
                Text = "COMMON BEGINNER TRAPS — AND HOW FORGE PREVENTS THEM",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77)),
                Margin = new Thickness(0, 8, 0, 8)
            });

            var trapGrid = new UniformGrid { Columns = Math.Min(3, track.CommonMistakes.Count) };
            foreach (var m in track.CommonMistakes)
            {
                var tc = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(26, 20, 30)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(82, 54, 42)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(11, 9, 11, 9),
                    Margin = new Thickness(0, 0, 8, 4)
                };
                var ts = new StackPanel();
                ts.Children.Add(new TextBlock { Text = $"⚠️ {m.Trap}", FontSize = 11.8, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(252, 211, 77)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
                ts.Children.Add(new TextBlock { Text = m.WhyItHurts, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
                ts.Children.Add(new TextBlock { Text = $"🛡️ {m.HowForgePreventsIt}", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183)), TextWrapping = TextWrapping.Wrap });
                tc.Child = ts;
                trapGrid.Children.Add(tc);
            }
            GuideDetailPanel.Children.Add(trapGrid);
        }

        // Where to run the finished weights
        GuideDetailPanel.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(14, 29, 39)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(24, 78, 104)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 10, 0, 0),
            Child = new TextBlock
            {
                Text = $"🚀 Where Your Weights Run: {track.WhereToRun}",
                FontSize = 11.6,
                Foreground = new SolidColorBrush(Color.FromRgb(165, 243, 252)),
                TextWrapping = TextWrapping.Wrap
            }
        });
    }

    private void OnGuideStepToggled(string trackId, string stepId, bool completed)
    {
        try
        {
            var updated = _orchestrator.Installer.SetGuideStepCompleted(trackId, stepId, completed);
            _completedSteps[trackId] = updated;
            RenderGuidePanel();
        }
        catch { }
    }

    private static Color TryParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private async Task RefreshWeightsAndHavenAsync()
    {
        try
        {
            var havenTask = Task.Run(() => _orchestrator.ProbeHavenAsync());
            var weightsTask = Task.Run(() => _orchestrator.ScanForgedWeights());
            await Task.WhenAll(havenTask, weightsTask);

            _havenStatus = havenTask.Result;
            _forgedWeights = weightsTask.Result;
            RenderWeightsPanel();
        }
        catch { }
    }

    private void RenderWeightsPanel()
    {
        if (WeightsListPanel == null || _havenStatus == null) return;

        HavenModelsDirBox.Text = _havenStatus.ModelsRootDir;
        HavenServerUrlBox.Text = _havenStatus.ServerUrl;
        HavenSummaryText.Text = _havenStatus.StatusSummary;

        if (_havenStatus.ServerOnline)
        {
            HavenStatusPillText.Text = "● HAVEN ONLINE";
            HavenStatusPillText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
            HavenStatusPillBorder.Background = new SolidColorBrush(Color.FromRgb(16, 58, 46));
            HavenStatusPillBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
        }
        else
        {
            HavenStatusPillText.Text = _havenStatus.ModelsDirExists ? "VAULT READY (OFFLINE)" : "READY TO CREATE VAULT";
            HavenStatusPillText.Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249));
            HavenStatusPillBorder.Background = new SolidColorBrush(Color.FromRgb(22, 43, 58));
            HavenStatusPillBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(6, 182, 212));
        }

        var c = _havenStatus.DeployedCountsByModality;
        int g(string k) => c.TryGetValue(k, out var v) ? v : 0;
        HavenCountsText.Text = $"In Haven Vault -> 🎙️ Voices: {g("voice")}  ·  🔥 Diffusion: {g("diffusion")}  ·  🧪 LoRAs: {g("lora")}  ·  🔬 LLMs: {g("llm")}  ·  🎵 Music: {g("music")}  ·  🎬 Video: {g("video")}";

        WeightsHeaderCountText.Text = $"DISCOVERED FORGED WEIGHTS ({_forgedWeights.Count}) · ZERO-COPY HEADER INSPECTED";
        WeightsListPanel.Children.Clear();

        if (_forgedWeights.Count == 0)
        {
            var empty = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(16, 18, 30)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(38, 43, 68)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18)
            };
            var es = new StackPanel();
            es.Children.Add(new TextBlock { Text = "No forged .gguf or .safetensors weights found in Ash Forge workspaces yet.", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 5) });
            es.Children.Add(new TextBlock
            {
                Text = $"Export a model from Vocal Forge, Diffusion Forge, LoRA Forge, or ModelStudio IDE into '{_orchestrator.Installer.WorkspacesDir}' — or click '🚀 Deploy Any Weight File...' above to inspect & send any weight file straight to Haven!",
                FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
            });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var bGuide = new Button { Content = "✨ Open First Model Guide", Style = (Style)FindResource("PrimaryBtn"), Margin = new Thickness(0, 0, 8, 0) };
            bGuide.Click += (_, _) => SelectNav("guide");
            var bPick = new Button { Content = "🚀 Pick a .gguf / .safetensors File..." };
            bPick.Click += OnDeployPickFileClick;
            row.Children.Add(bGuide);
            row.Children.Add(bPick);
            es.Children.Add(row);
            empty.Child = es;
            WeightsListPanel.Children.Add(empty);
            return;
        }

        foreach (var w in _forgedWeights)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(16, 18, 30)),
                BorderBrush = new SolidColorBrush(w.DeployedInHaven ? Color.FromRgb(16, 185, 129) : Color.FromRgb(38, 43, 68)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(13, 11, 13, 11),
                Margin = new Thickness(0, 0, 0, 9)
            };
            var dock = new DockPanel { LastChildFill = false };

            var left = new StackPanel { MaxWidth = 610 };
            var topLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            string icon = w.Modality switch { "voice" => "🎙️", "diffusion" => "🔥", "lora" => "🧪", "music" => "🎵", "video" => "🎬", _ => "🔬" };
            topLine.Children.Add(new TextBlock { Text = $"{icon} {w.FileName}", FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
            topLine.Children.Add(new Border
            {
                Background = new SolidColorBrush(w.DeployedInHaven ? Color.FromRgb(16, 58, 46) : Color.FromRgb(27, 23, 51)),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(9, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = w.DeployedInHaven ? $"✓ In Haven ({w.Modality})" : $"{w.Modality.ToUpperInvariant()} · {FormatWeightSize(w.SizeBytes)}",
                    FontFamily = new FontFamily("Consolas"), FontSize = 10.2,
                    Foreground = new SolidColorBrush(w.DeployedInHaven ? Color.FromRgb(110, 231, 183) : Color.FromRgb(196, 181, 253))
                }
            });
            left.Children.Add(topLine);
            left.Children.Add(new TextBlock { Text = $"{w.HeaderSummary} · fp:{w.FastFingerprint}", FontFamily = new FontFamily("Consolas"), FontSize = 10.8, Foreground = new SolidColorBrush(Color.FromRgb(103, 232, 249)), TextWrapping = TextWrapping.Wrap });
            left.Children.Add(new TextBlock { Text = $"Source: {w.FilePath}", FontFamily = new FontFamily("Consolas"), FontSize = 10.4, Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            DockPanel.SetDock(left, Dock.Left);
            dock.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string pathCopy = w.FilePath;
            string modCopy = w.Modality;
            var btnSend = new Button
            {
                Content = w.DeployedInHaven ? "↻ Re-Sync to Haven" : "🚀 Send to Haven",
                Style = (Style)FindResource(w.DeployedInHaven ? "EmeraldBtn" : "PrimaryBtn"),
                IsEnabled = w.HeaderValid
            };
            btnSend.Click += async (_, _) => await DeployWeightAsync(pathCopy, modCopy);
            right.Children.Add(btnSend);
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);

            card.Child = dock;
            WeightsListPanel.Children.Add(card);
        }
    }

    private async Task DeployWeightAsync(string sourcePath, string? modality)
    {
        WeightDeployReceiptBanner.Visibility = Visibility.Visible;
        WeightDeployReceiptText.Text = $"Verifying & deploying {Path.GetFileName(sourcePath)} to Haven (computing SHA-256)...";
        var res = await Task.Run(() => _orchestrator.DeployWeightToHaven(sourcePath, modality));
        WeightDeployReceiptText.Text = res.Success
            ? $"✓ {res.Message}\nProvenance receipt written: {res.TargetPath}.ashforge.json"
            : $"✕ {res.Message}";
        await RefreshWeightsAndHavenAsync();
    }

    private async void OnRefreshWeightsClick(object sender, RoutedEventArgs e) => await RefreshWeightsAndHavenAsync();

    private async void OnDeployPickFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Forged Model Weights (.gguf or .safetensors) to Inspect & Deploy to Haven",
            Filter = "Model Weights (*.gguf;*.safetensors)|*.gguf;*.safetensors|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        await DeployWeightAsync(dlg.FileName, null);
    }

    private async void OnAddWeightScanDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select an extra folder containing forged .gguf / .safetensors weights" };
        if (dlg.ShowDialog() != true) return;
        _orchestrator.Installer.UpdateHavenConfig(addExtraScanDir: dlg.FolderName);
        await RefreshWeightsAndHavenAsync();
    }

    private void OnBrowseHavenDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Haven AI Suite models root folder (e.g. HavenSuite\\models)" };
        if (dlg.ShowDialog() == true)
            HavenModelsDirBox.Text = dlg.FolderName;
    }

    private async void OnSaveHavenConfigClick(object sender, RoutedEventArgs e)
    {
        _orchestrator.Installer.UpdateHavenConfig(HavenModelsDirBox.Text, HavenServerUrlBox.Text);
        await RefreshWeightsAndHavenAsync();
    }

    private void OnOpenHavenUiClick(object sender, RoutedEventArgs e)
    {
        string url = _havenStatus?.ServerUrl ?? WeightsBridge.DefaultHavenServerUrl;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void OnOpenHavenModelsDirClick(object sender, RoutedEventArgs e)
    {
        string dir = _havenStatus?.ModelsRootDir ?? WeightsBridge.GetDefaultHavenModelsDir();
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }

    private void OnGetHavenPortalClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://haven.barrersoftware.com") { UseShellExecute = true }); } catch { }
    }

    private static string FormatWeightSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB"
        : $"{bytes / (1024.0 * 1024.0):F1} MB";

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
