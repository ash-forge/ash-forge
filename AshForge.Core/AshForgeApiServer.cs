// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace AshForge.Core;

/// <summary>
/// Zero-dependency HTTP REST server &amp; embedded Web Hub for the Ash Forge Application Orchestrator.
/// Runs with zero Windows Administrator / URLACL prompts on localhost or any Mesh VPN interface.
/// </summary>
public sealed class AshForgeApiServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly ForgeOrchestrator _orchestrator;
    private readonly string? _apiKey;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private readonly byte[] _embeddedHtml;

    public string BindAddress { get; }
    public int Port { get; private set; }
    public bool IsRunning => _listener != null;

    public AshForgeApiServer(ForgeOrchestrator orchestrator, string bindAddress = "127.0.0.1", int port = 18900, string? apiKey = null)
    {
        _orchestrator = orchestrator;
        BindAddress = string.IsNullOrWhiteSpace(bindAddress) ? "127.0.0.1" : bindAddress.Trim();
        Port = port;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _embeddedHtml = LoadEmbeddedHtml();
    }

    public void Start()
    {
        if (_listener != null) return;
        IPAddress ip = IPAddress.TryParse(BindAddress, out var parsed) ? parsed : IPAddress.Loopback;
        _listener = new TcpListener(ip, Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 15000;
            using NetworkStream stream = client.GetStream();

            var req = await ReadHttpRequestAsync(stream, ct);
            if (req == null) return;

            var (status, contentType, body) = await RouteAsync(req.Value.Method, req.Value.Path, req.Value.Query, req.Value.Headers, req.Value.Body, ct);
            await WriteHttpResponseAsync(stream, status, contentType, body, ct);
        }
    }

    private async Task<(string Status, string ContentType, byte[] Body)> RouteAsync(
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        byte[] bodyBytes,
        CancellationToken ct)
    {
        if (method == "OPTIONS")
            return ("204 No Content", "text/plain", []);

        if (method == "GET" && (path == "/" || path == "/index.html"))
            return ("200 OK", "text/html; charset=utf-8", _embeddedHtml);

        if (method == "GET" && path == "/api/health")
            return JsonOk(new { ok = true, service = "ash-forge-orchestrator", version = ForgeCatalog.OrchestratorVersion, root_dir = _orchestrator.Installer.RootDir });

        if (!IsAuthorized(headers))
            return JsonError("401 Unauthorized", "Missing or invalid API key.");

        try
        {
            if (method == "GET" && path == "/api/manifest")
            {
                bool refresh = query.Contains("refresh=true", StringComparison.OrdinalIgnoreCase) || query.Contains("refresh=1", StringComparison.OrdinalIgnoreCase);
                var manifest = await _orchestrator.Manifests.GetManifestAsync(refresh, ct);
                return JsonOk(new { ok = true, manifest });
            }

            if (method == "GET" && path == "/api/hardware")
            {
                bool refresh = query.Contains("refresh=true", StringComparison.OrdinalIgnoreCase) || query.Contains("refresh=1", StringComparison.OrdinalIgnoreCase);
                var hw = _orchestrator.GetHardwareProfile(refresh);
                var readiness = _orchestrator.EvaluateTrackReadiness(_orchestrator.Guides.Current, false);
                return JsonOk(new { ok = true, hardware = hw, readiness });
            }

            if (method == "GET" && path == "/api/guides")
            {
                bool refresh = query.Contains("refresh=true", StringComparison.OrdinalIgnoreCase) || query.Contains("refresh=1", StringComparison.OrdinalIgnoreCase);
                var guides = await _orchestrator.Guides.GetGuidesAsync(refresh, ct);
                var hw = _orchestrator.GetHardwareProfile(false);
                var readiness = _orchestrator.EvaluateTrackReadiness(guides, false);
                var completed = _orchestrator.Installer.GetCompletedGuideSteps();
                return JsonOk(new { ok = true, guides, hardware = hw, readiness, completed_steps = completed });
            }

            if (method == "POST" && path == "/api/guides/progress")
            {
                using var doc = ParseJson(bodyBytes);
                string trackId = GetStr(doc.RootElement, "track_id") ?? "";
                string stepId = GetStr(doc.RootElement, "step_id") ?? "";
                bool completed = doc.RootElement.TryGetProperty("completed", out var cEl) && cEl.ValueKind == JsonValueKind.True;
                var steps = _orchestrator.Installer.SetGuideStepCompleted(trackId, stepId, completed);
                return JsonOk(new { ok = true, track_id = trackId, completed_steps = steps });
            }

            if (method == "POST" && path == "/api/guides/reset")
            {
                using var doc = ParseJson(bodyBytes);
                string? trackId = GetStr(doc.RootElement, "track_id");
                _orchestrator.Installer.ResetGuideProgress(trackId);
                return JsonOk(new { ok = true, track_id = trackId ?? "all" });
            }

            if (method == "GET" && path == "/api/haven/status")
            {
                var haven = await _orchestrator.ProbeHavenAsync(ct);
                return JsonOk(new { ok = true, haven });
            }

            if (method == "POST" && path == "/api/haven/config")
            {
                using var doc = ParseJson(bodyBytes);
                string? modelsDir = GetStr(doc.RootElement, "models_dir");
                string? serverUrl = GetStr(doc.RootElement, "server_url");
                string? scanDir = GetStr(doc.RootElement, "add_scan_dir");
                _orchestrator.Installer.UpdateHavenConfig(modelsDir, serverUrl, scanDir);
                var haven = await _orchestrator.ProbeHavenAsync(ct);
                return JsonOk(new { ok = true, haven });
            }

            if (method == "GET" && path == "/api/weights")
            {
                var haven = await _orchestrator.ProbeHavenAsync(ct);
                var weights = _orchestrator.ScanForgedWeights();
                return JsonOk(new { ok = true, haven, weights });
            }

            if (method == "POST" && path == "/api/weights/deploy")
            {
                using var doc = ParseJson(bodyBytes);
                string filePath = GetStr(doc.RootElement, "file_path") ?? "";
                string? modality = GetStr(doc.RootElement, "modality");
                var res = _orchestrator.DeployWeightToHaven(filePath, modality);
                return res.Success ? JsonOk(new { ok = true, result = res }) : JsonError("400 Bad Request", res.Message);
            }

            if (method == "GET" && path == "/api/status")
            {
                bool refresh = query.Contains("refresh=true", StringComparison.OrdinalIgnoreCase) || query.Contains("refresh=1", StringComparison.OrdinalIgnoreCase);
                var apps = await _orchestrator.GetAllStatusesAsync(refresh, ct);
                var selfUpdate = await _orchestrator.GetSelfUpdateStatusAsync(refresh, ct);
                var manifest = _orchestrator.Manifests.Current;
                return JsonOk(new
                {
                    ok = true,
                    orchestrator_version = ForgeCatalog.OrchestratorVersion,
                    root_dir = _orchestrator.Installer.RootDir,
                    apps_dir = _orchestrator.Installer.AppsDir,
                    workspaces_dir = _orchestrator.Installer.WorkspacesDir,
                    manifest_source = manifest.Source,
                    manifest_updated_at = manifest.UpdatedAtUtc,
                    announcements = manifest.Announcements,
                    self_update = selfUpdate,
                    updates_available = apps.Count(a => a.UpdateAvailable),
                    running_count = apps.Count(a => a.Runtime.DesktopRunning || a.Runtime.WebRunning),
                    apps,
                    jobs = _orchestrator.ListJobs()
                });
            }

            if (method == "GET" && path == "/api/jobs")
                return JsonOk(new { ok = true, jobs = _orchestrator.ListJobs() });

            if (method == "GET" && path.StartsWith("/api/jobs/", StringComparison.Ordinal))
            {
                string jobId = Uri.UnescapeDataString(path["/api/jobs/".Length..]);
                var job = _orchestrator.GetJob(jobId);
                return job != null ? JsonOk(new { ok = true, job }) : JsonError("404 Not Found", "Job not found.");
            }

            if (method == "GET" && path.StartsWith("/api/apps/", StringComparison.Ordinal) && path.EndsWith("/logs", StringComparison.Ordinal))
            {
                string appId = Uri.UnescapeDataString(path["/api/apps/".Length..^"/logs".Length]);
                return JsonOk(new { ok = true, app_id = appId, logs = _orchestrator.GetLogs(appId) });
            }

            if (method == "POST" && path == "/api/apps/install")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                var job = _orchestrator.StartInstallOrUpdateJob(appId);
                return JsonOk(new { ok = true, job });
            }

            if (method == "POST" && path == "/api/apps/update-all")
            {
                var statuses = await _orchestrator.GetAllStatusesAsync(refreshReleases: true, ct);
                var jobs = statuses.Where(s => s.UpdateAvailable).Select(s => _orchestrator.StartInstallOrUpdateJob(s.App.Id)).ToList();
                return JsonOk(new { ok = true, started = jobs.Count, jobs });
            }

            if (method == "POST" && path == "/api/apps/link")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                string dir = GetStr(doc.RootElement, "directory") ?? "";
                string? ver = GetStr(doc.RootElement, "version");
                var app = _orchestrator.FindApp(appId) ?? throw new KeyNotFoundException($"Unknown studio '{appId}'.");
                var res = _orchestrator.Installer.LinkLocalDirectory(app, dir, ver);
                return res.Success ? JsonOk(new { ok = true, result = res }) : JsonError("400 Bad Request", res.Message);
            }

            if (method == "POST" && path == "/api/apps/uninstall")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                bool removed = _orchestrator.Installer.Uninstall(appId, () => _orchestrator.Stop(appId));
                return JsonOk(new { ok = true, removed, app_id = appId });
            }

            if (method == "POST" && path == "/api/apps/launch")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                string? modeStr = GetStr(doc.RootElement, "mode");
                ForgeLaunchMode? mode = Enum.TryParse<ForgeLaunchMode>(modeStr, true, out var parsedMode) ? parsedMode : null;
                int? port = doc.RootElement.TryGetProperty("port", out var pEl) && pEl.TryGetInt32(out int pv) ? pv : null;
                string? host = GetStr(doc.RootElement, "host");
                var rt = _orchestrator.Launch(appId, mode, port, host);
                return JsonOk(new { ok = true, runtime = rt });
            }

            if (method == "POST" && path == "/api/apps/stop")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                if (appId.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    _orchestrator.StopAll();
                    return JsonOk(new { ok = true, stopped = "all" });
                }
                bool stopped = _orchestrator.Stop(appId);
                return JsonOk(new { ok = true, stopped, app_id = appId });
            }

            if (method == "POST" && path == "/api/apps/prefs")
            {
                using var doc = ParseJson(bodyBytes);
                string appId = GetStr(doc.RootElement, "app_id") ?? "";
                string? modeStr = GetStr(doc.RootElement, "mode");
                ForgeLaunchMode? mode = Enum.TryParse<ForgeLaunchMode>(modeStr, true, out var parsedMode) ? parsedMode : null;
                int? port = doc.RootElement.TryGetProperty("port", out var pEl) && pEl.TryGetInt32(out int pv) ? pv : null;
                string? host = GetStr(doc.RootElement, "host");
                var rec = _orchestrator.Installer.UpdateAppPreferences(appId, mode, port, host);
                return JsonOk(new { ok = true, installed = rec });
            }

            return JsonError("404 Not Found", $"Endpoint not found: {method} {path}");
        }
        catch (JsonException jex)
        {
            return JsonError("400 Bad Request", $"Invalid JSON payload: {jex.Message}");
        }
        catch (Exception ex)
        {
            return JsonError("400 Bad Request", ex.Message);
        }
    }

    private bool IsAuthorized(Dictionary<string, string> headers)
    {
        if (string.IsNullOrEmpty(_apiKey)) return true;
        if (headers.TryGetValue("Authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth["Bearer ".Length..].Trim().Equals(_apiKey, StringComparison.Ordinal);
        if (headers.TryGetValue("X-Api-Key", out var xk))
            return xk.Trim().Equals(_apiKey, StringComparison.Ordinal);
        return false;
    }

    private static (string, string, byte[]) JsonOk(object obj) =>
        ("200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj, JsonOpts)));

    private static (string, string, byte[]) JsonError(string status, string error) =>
        (status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, error }, JsonOpts)));

    private static JsonDocument ParseJson(byte[] bytes) =>
        bytes.Length == 0 ? JsonDocument.Parse("{}") : JsonDocument.Parse(bytes);

    private static string? GetStr(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static async Task<(string Method, string Path, string Query, Dictionary<string, string> Headers, byte[] Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buf = new byte[65536];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0 && ms.Length < 128 * 1024)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
        }
        if (headerEnd < 0) return null;

        string headerText = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        string[] reqLine = lines[0].Split(' ');
        if (reqLine.Length < 2) return null;

        string method = reqLine[0].Trim().ToUpperInvariant();
        string rawTarget = reqLine[1].Trim();
        int qIdx = rawTarget.IndexOf('?');
        string path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        string query = qIdx >= 0 ? rawTarget[(qIdx + 1)..] : "";

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int contentLen = headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, out int cl) ? Math.Clamp(cl, 0, 16 * 1024 * 1024) : 0;
        int bodyStart = headerEnd + 4;
        int alreadyHave = (int)ms.Length - bodyStart;
        byte[] body = new byte[contentLen];
        if (contentLen > 0)
        {
            int toCopy = Math.Min(alreadyHave, contentLen);
            if (toCopy > 0) Buffer.BlockCopy(ms.GetBuffer(), bodyStart, body, 0, toCopy);
            int offset = toCopy;
            while (offset < contentLen)
            {
                int n = await stream.ReadAsync(body.AsMemory(offset, contentLen - offset), ct);
                if (n <= 0) break;
                offset += n;
            }
        }

        return (method, path, query, headers, body);
    }

    private static int FindHeaderEnd(byte[] buf, int len)
    {
        for (int i = 0; i <= len - 4; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, string status, string contentType, byte[] body, CancellationToken ct)
    {
        string hdr =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Access-Control-Allow-Origin: *\r\n" +
            $"Access-Control-Allow-Headers: Content-Type, Authorization, X-Api-Key\r\n" +
            $"Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            $"Cache-Control: no-store\r\n" +
            $"Connection: close\r\n\r\n";
        byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
        await stream.WriteAsync(hdrBytes, ct);
        if (body.Length > 0) await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static byte[] LoadEmbeddedHtml()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("AshForge.Core.WebUi.index.html");
        if (s == null) return Encoding.UTF8.GetBytes("<h1>Ash Forge Orchestrator</h1>");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        if (_acceptLoop != null)
            try { await _acceptLoop; } catch { }
        _cts?.Dispose();
    }
}
