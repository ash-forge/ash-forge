// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AshForge.Core;

/// <summary>
/// Application Orchestrator managing Desktop, Web, and Both launch modes, live process lifecycle,
/// HTTP health probing, ring-buffered stdout/stderr logs, and background install/update jobs
/// across all Ash Forge Creation Studios.
/// </summary>
public sealed class ForgeOrchestrator : IDisposable
{
    private sealed class ManagedAppProcess
    {
        public readonly object Sync = new();
        public Process? DesktopProc;
        public Process? WebProc;
        public string? WebUrl;
        public string? LastError;
        public DateTimeOffset? StartedAtUtc;
        public readonly Queue<string> LogLines = new();

        public void AppendLog(string line)
        {
            lock (Sync)
            {
                LogLines.Enqueue($"[{DateTime.Now:HH:mm:ss}] {line}");
                while (LogLines.Count > 250) LogLines.Dequeue();
            }
        }
    }

    private sealed class MutableJob
    {
        public required string JobId { get; init; }
        public required string AppId { get; init; }
        public required string Kind { get; init; }
        public string Status = "running";
        public double ProgressPercent;
        public string Stage = "starting";
        public string Message = "Initializing...";
        public DateTimeOffset StartedAtUtc = DateTimeOffset.UtcNow;
        public DateTimeOffset? FinishedAtUtc;
        public readonly List<string> Logs = new();
        public readonly object Sync = new();

        public OrchestratorOperationJob ToSnapshot()
        {
            lock (Sync)
            {
                return new OrchestratorOperationJob(
                    JobId, AppId, Kind, Status, ProgressPercent, Stage, Message,
                    StartedAtUtc, FinishedAtUtc, Logs.ToArray());
            }
        }
    }

    public ForgeInstaller Installer { get; }
    public GitHubReleaseClient Releases { get; }

    private readonly ConcurrentDictionary<string, ManagedAppProcess> _procs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MutableJob> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _healthHttp = new() { Timeout = TimeSpan.FromMilliseconds(1400) };

    public event Action<string, string>? AppLogReceived;

    public ForgeOrchestrator(string? rootDir = null, HttpMessageHandler? customGitHubHandler = null)
    {
        Installer = new ForgeInstaller(rootDir);
        Releases = new GitHubReleaseClient(Path.Combine(Installer.RootDir, "cache"), customHandler: customGitHubHandler);
    }

    public async Task<IReadOnlyList<ForgeAppStatusView>> GetAllStatusesAsync(bool refreshReleases = false, CancellationToken ct = default)
    {
        var tasks = ForgeCatalog.DefaultApps.Select(app => GetAppStatusAsync(app, refreshReleases, ct));
        return await Task.WhenAll(tasks);
    }

    public async Task<ForgeAppStatusView> GetAppStatusAsync(ForgeAppDefinition app, bool refreshRelease = false, CancellationToken ct = default)
    {
        InstalledAppRecord? installed = Installer.GetInstalled(app.Id);
        GitHubReleaseInfo? release = await Releases.GetLatestReleaseAsync(app.GitHubRepo, refreshRelease, ct);
        GitHubReleaseAsset? recAsset = ForgeCatalog.PickPlatformAsset(app, release);
        bool updateAvail = installed != null && !installed.IsLinkedLocal && release != null
                        && ForgeCatalog.IsNewerVersion(installed.InstalledVersion, release.TagName);

        var runtime = await GetRuntimeStatusAsync(app, installed, ct);
        int port = installed?.CustomWebPort is >= 1024 ? installed.CustomWebPort : app.DefaultWebPort;
        string host = string.IsNullOrWhiteSpace(installed?.WebBindHost) ? "127.0.0.1" : installed.WebBindHost;
        string effectiveUrl = runtime.WebUrl ?? $"http://{(host == "0.0.0.0" ? "127.0.0.1" : host)}:{port}/";

        return new ForgeAppStatusView(
            App: app,
            IsInstalled: installed != null,
            Installed: installed,
            LatestRelease: release,
            UpdateAvailable: updateAvail,
            LatestVersion: release?.TagName,
            RecommendedAssetName: recAsset?.Name,
            RecommendedAssetBytes: recAsset?.SizeBytes ?? 0,
            Runtime: runtime,
            EffectiveWebUrl: effectiveUrl);
    }

    public async Task<AppRuntimeStatus> GetRuntimeStatusAsync(ForgeAppDefinition app, InstalledAppRecord? installed = null, CancellationToken ct = default)
    {
        installed ??= Installer.GetInstalled(app.Id);
        var mp = _procs.GetOrAdd(app.Id, _ => new ManagedAppProcess());

        bool desktopRunning = false;
        int? desktopPid = null;
        bool webRunning = false;
        int? webPid = null;
        string? webUrl;
        string? lastErr;
        DateTimeOffset? startedAt;

        lock (mp.Sync)
        {
            if (mp.DesktopProc != null && !SafeHasExited(mp.DesktopProc))
            {
                desktopRunning = true;
                desktopPid = mp.DesktopProc.Id;
            }
            else
            {
                mp.DesktopProc = null;
            }

            if (mp.WebProc != null && !SafeHasExited(mp.WebProc))
            {
                webRunning = true;
                webPid = mp.WebProc.Id;
            }
            else
            {
                mp.WebProc = null;
            }

            webUrl = mp.WebUrl;
            lastErr = mp.LastError;
            startedAt = mp.StartedAtUtc;
        }

        bool webHealthy = false;
        if (app.SupportsWeb && (webRunning || desktopRunning))
        {
            int port = installed?.CustomWebPort is >= 1024 ? installed.CustomWebPort : app.DefaultWebPort;
            string host = string.IsNullOrWhiteSpace(installed?.WebBindHost) ? "127.0.0.1" : installed.WebBindHost;
            string probeBase = webUrl ?? $"http://{(host == "0.0.0.0" ? "127.0.0.1" : host)}:{port}";
            string probeUrl = probeBase.TrimEnd('/') + app.HealthPath;
            try
            {
                using var resp = await _healthHttp.GetAsync(probeUrl, ct);
                webHealthy = resp.IsSuccessStatusCode;
                if (webHealthy && webUrl == null)
                    webUrl = probeBase.TrimEnd('/') + "/";
            }
            catch { webHealthy = false; }
        }

        return new AppRuntimeStatus(app.Id, desktopRunning, desktopPid, webRunning, webPid, webUrl, webHealthy, lastErr, startedAt);
    }

    public AppRuntimeStatus Launch(string appId, ForgeLaunchMode? modeOverride = null, int? portOverride = null, string? hostOverride = null)
    {
        var app = ForgeCatalog.FindById(appId)
            ?? throw new KeyNotFoundException($"Unknown Ash Forge studio: '{appId}'.");
        var installed = Installer.GetInstalled(app.Id)
            ?? throw new InvalidOperationException($"{app.Name} is not installed yet. Install or link it first.");

        var mode = modeOverride ?? installed.PreferredMode;
        if (mode == ForgeLaunchMode.Web && !app.SupportsWeb)
            throw new NotSupportedException($"{app.Name} does not have a headless Web mode; launch it in Desktop mode.");
        if (mode == ForgeLaunchMode.Desktop && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            mode = app.SupportsWeb ? ForgeLaunchMode.Web : throw new PlatformNotSupportedException($"{app.Name} Desktop requires Windows.");
        if (mode == ForgeLaunchMode.Both && !app.SupportsWeb)
            mode = ForgeLaunchMode.Desktop;

        int port = portOverride is >= 1024 and <= 65535
            ? portOverride.Value
            : (installed.CustomWebPort is >= 1024 ? installed.CustomWebPort : app.DefaultWebPort);
        string host = !string.IsNullOrWhiteSpace(hostOverride)
            ? hostOverride.Trim()
            : (string.IsNullOrWhiteSpace(installed.WebBindHost) ? "127.0.0.1" : installed.WebBindHost);

        // Save user's chosen mode/port/host so future launches remember it
        Installer.UpdateAppPreferences(app.Id, mode, port, host);

        var (desktopExe, webExe) = (installed.DesktopExecutablePath, installed.WebExecutablePath);
        if ((desktopExe == null || !File.Exists(desktopExe)) || (webExe == null || !File.Exists(webExe)))
            (desktopExe, webExe) = ForgeInstaller.DiscoverExecutables(installed.InstallDir, app);

        string appWorkspace = Path.Combine(Installer.WorkspacesDir, app.Id);
        Directory.CreateDirectory(appWorkspace);

        var mp = _procs.GetOrAdd(app.Id, _ => new ManagedAppProcess());
        lock (mp.Sync)
        {
            mp.LastError = null;
            mp.StartedAtUtc = DateTimeOffset.UtcNow;

            bool wantWeb = mode is ForgeLaunchMode.Web or ForgeLaunchMode.Both;
            bool wantDesktop = mode is ForgeLaunchMode.Desktop or ForgeLaunchMode.Both;

            if (wantWeb && (mp.WebProc == null || SafeHasExited(mp.WebProc)))
            {
                if (string.IsNullOrWhiteSpace(webExe) || !File.Exists(webExe))
                    throw new FileNotFoundException($"Web/CLI executable not found for {app.Name}.", app.WebExeWindows);

                string args = app.WebServeArgsTemplate
                    .Replace("{host}", host, StringComparison.Ordinal)
                    .Replace("{port}", port.ToString(), StringComparison.Ordinal)
                    .Replace("{workspace}", appWorkspace, StringComparison.Ordinal);

                var psi = new ProcessStartInfo
                {
                    FileName = webExe,
                    Arguments = args,
                    WorkingDirectory = appWorkspace,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {Path.GetFileName(webExe)}");
                proc.OutputDataReceived += (_, e) => { if (e.Data != null) RecordLog(app.Id, mp, $"[web] {e.Data}"); };
                proc.ErrorDataReceived += (_, e) => { if (e.Data != null) RecordLog(app.Id, mp, $"[web:err] {e.Data}"); };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                mp.WebProc = proc;
                mp.WebUrl = $"http://{(host == "0.0.0.0" ? "127.0.0.1" : host)}:{port}/";
                RecordLog(app.Id, mp, $"Launched Web Studio (PID {proc.Id}) -> {mp.WebUrl}");
            }

            if (wantDesktop && (mp.DesktopProc == null || SafeHasExited(mp.DesktopProc)))
            {
                if (string.IsNullOrWhiteSpace(desktopExe) || !File.Exists(desktopExe))
                    throw new FileNotFoundException($"Desktop executable not found for {app.Name}.", app.DesktopExeWindows);

                var psi = new ProcessStartInfo
                {
                    FileName = desktopExe,
                    WorkingDirectory = appWorkspace,
                    UseShellExecute = true
                };
                var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {Path.GetFileName(desktopExe)}");
                mp.DesktopProc = proc;
                RecordLog(app.Id, mp, $"Launched Desktop Studio (PID {proc.Id}) -> {Path.GetFileName(desktopExe)}");
            }
        }

        return GetRuntimeStatusAsync(app, installed).GetAwaiter().GetResult();
    }

    public bool Stop(string appId, bool stopDesktop = true, bool stopWeb = true)
    {
        if (!_procs.TryGetValue(appId, out var mp))
            return false;

        bool stoppedAny = false;
        lock (mp.Sync)
        {
            if (stopWeb && mp.WebProc != null)
            {
                stoppedAny |= KillProcessTree(mp.WebProc);
                mp.WebProc = null;
                mp.WebUrl = null;
                RecordLog(appId, mp, "Stopped Web Studio process.");
            }
            if (stopDesktop && mp.DesktopProc != null)
            {
                stoppedAny |= KillProcessTree(mp.DesktopProc);
                mp.DesktopProc = null;
                RecordLog(appId, mp, "Stopped Desktop Studio process.");
            }
        }
        return stoppedAny;
    }

    public void StopAll()
    {
        foreach (string id in _procs.Keys.ToArray())
            Stop(id);
    }

    public IReadOnlyList<string> GetLogs(string appId)
    {
        if (!_procs.TryGetValue(appId, out var mp)) return [];
        lock (mp.Sync) return mp.LogLines.ToArray();
    }

    public OrchestratorOperationJob StartInstallOrUpdateJob(string appId)
    {
        var app = ForgeCatalog.FindById(appId)
            ?? throw new KeyNotFoundException($"Unknown studio '{appId}'.");
        bool isUpdate = Installer.GetInstalled(app.Id) != null;

        var job = new MutableJob
        {
            JobId = $"job_{Guid.NewGuid():N}"[..16],
            AppId = app.Id,
            Kind = isUpdate ? "update" : "install"
        };
        _jobs[job.JobId] = job;

        _ = Task.Run(async () =>
        {
            try
            {
                var res = await Installer.InstallOrUpdateFromReleaseAsync(
                    app,
                    Releases,
                    onProgress: ev =>
                    {
                        lock (job.Sync)
                        {
                            job.Stage = ev.Stage;
                            job.ProgressPercent = ev.Percent;
                            job.Message = ev.Message;
                            if (job.Logs.Count == 0 || job.Logs[^1] != ev.Message)
                                job.Logs.Add(ev.Message);
                        }
                    },
                    stopBeforeSwap: () => Stop(app.Id));

                lock (job.Sync)
                {
                    job.Status = res.Success ? "completed" : "failed";
                    job.ProgressPercent = res.Success ? 100 : job.ProgressPercent;
                    job.Message = res.Message;
                    job.Logs.Add(res.Message);
                    job.FinishedAtUtc = DateTimeOffset.UtcNow;
                }
            }
            catch (Exception ex)
            {
                lock (job.Sync)
                {
                    job.Status = "failed";
                    job.Message = ex.Message;
                    job.Logs.Add($"ERROR: {ex.Message}");
                    job.FinishedAtUtc = DateTimeOffset.UtcNow;
                }
            }
        });

        return job.ToSnapshot();
    }

    public IReadOnlyList<OrchestratorOperationJob> ListJobs() =>
        _jobs.Values.Select(j => j.ToSnapshot()).OrderByDescending(j => j.StartedAtUtc).Take(30).ToList();

    public OrchestratorOperationJob? GetJob(string jobId) =>
        _jobs.TryGetValue(jobId, out var j) ? j.ToSnapshot() : null;

    public async Task<IReadOnlyList<InstallResult>> UpdateAllInstalledAsync(
        Action<InstallProgressEvent>? onProgress = null,
        CancellationToken ct = default)
    {
        var results = new List<InstallResult>();
        var statuses = await GetAllStatusesAsync(refreshReleases: true, ct);
        foreach (var st in statuses.Where(s => s.UpdateAvailable))
        {
            var r = await Installer.InstallOrUpdateFromReleaseAsync(
                st.App, Releases, onProgress, stopBeforeSwap: () => Stop(st.App.Id), ct);
            results.Add(r);
        }
        return results;
    }

    private void RecordLog(string appId, ManagedAppProcess mp, string message)
    {
        mp.AppendLog(message);
        AppLogReceived?.Invoke(appId, message);
    }

    private static bool SafeHasExited(Process p)
    {
        try { return p.HasExited; } catch { return true; }
    }

    private static bool KillProcessTree(Process p)
    {
        try
        {
            if (p.HasExited) return false;
            try { p.CloseMainWindow(); } catch { }
            if (!p.WaitForExit(1200))
                p.Kill(entireProcessTree: true);
            return true;
        }
        catch { return false; }
        finally { try { p.Dispose(); } catch { } }
    }

    public void Dispose()
    {
        StopAll();
        _healthHttp.Dispose();
        Releases.Dispose();
    }
}
