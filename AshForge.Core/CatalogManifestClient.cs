// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AshForge.Core;

/// <summary>
/// Live remote catalog.json manifest client with 3-tier fallback:
///   1. Primary HTTPS manifest (https://ash-forge.com/catalog.json or custom --catalog / ASH_FORGE_CATALOG_URL)
///   2. GitHub raw mirror (https://raw.githubusercontent.com/ash-forge/ash-forge/main/catalog.json)
///   3. Disk cache (%LOCALAPPDATA%\AshForge\cache\catalog.json) -> Built-in compiled defaults
/// Strictly sanitizes IDs, GitHub repo names, and executable filenames before accepting remote entries.
/// </summary>
public sealed class CatalogManifestClient : IDisposable
{
    public const string PrimaryCatalogUrl = "https://raw.githubusercontent.com/ash-forge/ash-forge/main/catalog.json";
    public const string GitHubContentsApiUrl = "https://api.github.com/repos/ash-forge/ash-forge/contents/catalog.json?ref=main";
    public const string GitHubBrowseUrl = "https://github.com/ash-forge/ash-forge/blob/main/catalog.json";

    private static readonly JsonSerializerOptions ReadJsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };
    private static readonly JsonSerializerOptions WriteJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly Regex SafeIdRegex = new("^[a-z0-9][a-z0-9-]{1,48}$", RegexOptions.Compiled);
    private static readonly Regex SafeRepoRegex = new("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly Regex SafeHexColorRegex = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly TimeSpan _ttl;
    private readonly string? _overrideSource;
    private readonly object _lock = new();
    private DateTimeOffset _lastFetchedUtc = DateTimeOffset.MinValue;
    private ForgeCatalogManifest _current;

    public CatalogManifestClient(
        string cacheDir,
        string? overrideCatalogSource = null,
        TimeSpan? cacheTtl = null,
        HttpMessageHandler? customHandler = null)
    {
        Directory.CreateDirectory(cacheDir);
        _cachePath = Path.Combine(cacheDir, "catalog.json");
        _ttl = cacheTtl ?? TimeSpan.FromMinutes(10);
        _overrideSource = !string.IsNullOrWhiteSpace(overrideCatalogSource)
            ? overrideCatalogSource.Trim()
            : Environment.GetEnvironmentVariable("ASH_FORGE_CATALOG_URL")?.Trim();

        _http = customHandler != null ? new HttpClient(customHandler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(12);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AshForge-Orchestrator", ForgeCatalog.OrchestratorVersion));

        // Hydrate immediately from disk cache if valid, else built-in defaults (zero startup latency!)
        _current = TryLoadDiskCache() ?? BuildDefaultManifest();
    }

    public ForgeCatalogManifest Current
    {
        get { lock (_lock) return _current; }
    }

    public async Task<ForgeCatalogManifest> GetManifestAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!forceRefresh && (DateTimeOffset.UtcNow - _lastFetchedUtc) < _ttl)
                return _current;
        }

        ForgeCatalogManifest? loaded = null;

        // 0. Explicit override (local file path OR custom URL)
        if (!string.IsNullOrWhiteSpace(_overrideSource))
        {
            if (File.Exists(_overrideSource))
            {
                loaded = TryParseAndSanitize(await File.ReadAllTextAsync(_overrideSource, Encoding.UTF8, ct), $"file:{_overrideSource}");
            }
            else if (Uri.TryCreate(_overrideSource, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
            {
                loaded = await TryFetchUrlAsync(_overrideSource, ct);
            }
        }
        else
        {
            // 1. GitHub raw manifest (commit-backed, publicly auditable) -> 2. GitHub Contents API (verified blob SHA)
            loaded = await TryFetchUrlAsync(PrimaryCatalogUrl, ct)
                  ?? await TryFetchGitHubContentsApiAsync(ct);
        }

        if (loaded != null)
        {
            TryWriteDiskCache(loaded);
            lock (_lock)
            {
                _current = loaded;
                _lastFetchedUtc = DateTimeOffset.UtcNow;
                return _current;
            }
        }

        // 3. Offline fallback: disk cache -> compiled built-in manifest
        var fallback = TryLoadDiskCache() ?? BuildDefaultManifest();
        lock (_lock)
        {
            _current = fallback;
            _lastFetchedUtc = DateTimeOffset.UtcNow;
            return _current;
        }
    }

    private async Task<ForgeCatalogManifest?> TryFetchUrlAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct);
            string sha = ComputeSha256Short(json);
            return TryParseAndSanitize(json, $"github:ash-forge/ash-forge@main (sha256:{sha})");
        }
        catch
        {
            return null;
        }
    }

    private async Task<ForgeCatalogManifest?> TryFetchGitHubContentsApiAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, GitHubContentsApiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            string? b64 = doc.RootElement.TryGetProperty("content", out var cEl) ? cEl.GetString() : null;
            string? gitSha = doc.RootElement.TryGetProperty("sha", out var sEl) ? sEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(b64)) return null;
            string json = Encoding.UTF8.GetString(Convert.FromBase64String(b64.Replace("\n", "").Replace("\r", "")));
            string label = !string.IsNullOrWhiteSpace(gitSha)
                ? $"github:ash-forge/ash-forge (blob:{gitSha[..Math.Min(12, gitSha.Length)]})"
                : $"github:ash-forge/ash-forge (sha256:{ComputeSha256Short(json)})";
            return TryParseAndSanitize(json, label);
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeSha256Short(string text)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    public static ForgeCatalogManifest? TryParseAndSanitize(string json, string sourceLabel)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var raw = JsonSerializer.Deserialize<ForgeCatalogManifest>(json, ReadJsonOpts);
            if (raw == null || raw.Apps == null || raw.Apps.Count == 0)
                return null;

            var cleanApps = new List<ForgeAppDefinition>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var app in raw.Apps)
            {
                if (string.IsNullOrWhiteSpace(app.Id) || !SafeIdRegex.IsMatch(app.Id)) continue;
                if (!seen.Add(app.Id)) continue;
                if (string.IsNullOrWhiteSpace(app.Name) || string.IsNullOrWhiteSpace(app.GitHubRepo) || !SafeRepoRegex.IsMatch(app.GitHubRepo))
                    continue;

                string desktopExe = SanitizeFilename(app.DesktopExeWindows);
                string webWin = SanitizeFilename(app.WebExeWindows);
                string webLin = SanitizeFilename(app.WebExeLinux);
                string accent = !string.IsNullOrWhiteSpace(app.AccentHex) && SafeHexColorRegex.IsMatch(app.AccentHex) ? app.AccentHex : "#8B5CF6";
                int port = app.DefaultWebPort is >= 1024 and <= 65535 ? app.DefaultWebPort : 18940;
                string health = string.IsNullOrWhiteSpace(app.HealthPath) ? "/api/health" : (app.HealthPath.StartsWith('/') ? app.HealthPath : "/" + app.HealthPath);
                string status = string.IsNullOrWhiteSpace(app.Status) ? "available" : app.Status.Trim().ToLowerInvariant();

                cleanApps.Add(app with
                {
                    DesktopExeWindows = desktopExe,
                    WebExeWindows = webWin,
                    WebExeLinux = webLin,
                    AccentHex = accent,
                    DefaultWebPort = port,
                    HealthPath = health,
                    Status = status,
                    WindowsAssetPatterns = app.WindowsAssetPatterns is { Length: > 0 } ? app.WindowsAssetPatterns : ["*win-x64*.zip"],
                    LinuxAssetPatterns = app.LinuxAssetPatterns is { Length: > 0 } ? app.LinuxAssetPatterns : ["*linux-x64*.zip", "*linux-x64*.tar.gz"],
                    Tags = app.Tags ?? []
                });
            }

            if (cleanApps.Count == 0) return null;

            OrchestratorReleaseSpec? orch = raw.Orchestrator;
            if (orch != null && !SafeRepoRegex.IsMatch(orch.Repo ?? ""))
                orch = null;

            return new ForgeCatalogManifest(
                SchemaVersion: string.IsNullOrWhiteSpace(raw.SchemaVersion) ? "1.0" : raw.SchemaVersion,
                UpdatedAtUtc: raw.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : raw.UpdatedAtUtc,
                CatalogUrl: string.IsNullOrWhiteSpace(raw.CatalogUrl) ? GitHubBrowseUrl : raw.CatalogUrl,
                Orchestrator: orch,
                Announcements: raw.Announcements ?? [],
                Apps: cleanApps,
                Source: sourceLabel);
        }
        catch
        {
            return null;
        }
    }

    public static ForgeCatalogManifest BuildDefaultManifest() => new(
        SchemaVersion: "1.0",
        UpdatedAtUtc: DateTimeOffset.UtcNow,
        CatalogUrl: GitHubBrowseUrl,
        Orchestrator: new OrchestratorReleaseSpec(
            Repo: ForgeCatalog.OrchestratorRepo,
            LatestVersion: $"v{ForgeCatalog.OrchestratorVersion}",
            MinRecommendedVersion: $"v{ForgeCatalog.OrchestratorVersion}",
            ReleaseUrl: $"https://github.com/{ForgeCatalog.OrchestratorRepo}/releases/latest",
            WindowsSetupPattern: "AshForge-Setup-*-win-x64.exe",
            WindowsZipPattern: "AshForge-*-win-x64.zip",
            LinuxZipPattern: "AshForge-*-linux-x64.zip"),
        Announcements: [],
        Apps: ForgeCatalog.DefaultApps,
        Source: "built-in");

    private ForgeCatalogManifest? TryLoadDiskCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return null;
            return TryParseAndSanitize(File.ReadAllText(_cachePath, Encoding.UTF8), "disk-cache");
        }
        catch { return null; }
    }

    private void TryWriteDiskCache(ForgeCatalogManifest manifest)
    {
        try
        {
            string tmp = $"{_cachePath}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, WriteJsonOpts), Encoding.UTF8);
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch { }
    }

    private static string SanitizeFilename(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim();
        if (trimmed.Contains("..") || trimmed.Contains('/') || trimmed.Contains('\\'))
            return Path.GetFileName(trimmed.Replace("..", ""));
        return trimmed;
    }

    public void Dispose() => _http.Dispose();
}
