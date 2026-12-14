// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AshForge.Core;

/// <summary>
/// GitHub-exclusive First-Time Builder Guide client (guides.json) with transparent fallback chain:
///   1. GitHub raw manifest (https://raw.githubusercontent.com/ash-forge/ash-forge/main/guides.json)
///   2. GitHub Contents API (verified blob SHA)
///   3. Disk cache (%LOCALAPPDATA%\AshForge\cache\guides.json) -> Embedded compiled guides.json
/// </summary>
public sealed class BuilderGuideClient : IDisposable
{
    public const string PrimaryGuidesUrl = "https://raw.githubusercontent.com/ash-forge/ash-forge/main/guides.json";
    public const string GitHubContentsApiUrl = "https://api.github.com/repos/ash-forge/ash-forge/contents/guides.json?ref=main";
    public const string GitHubBrowseUrl = "https://github.com/ash-forge/ash-forge/blob/main/guides.json";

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
    private static readonly Regex SafeHexColorRegex = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly TimeSpan _ttl;
    private readonly string? _overrideSource;
    private readonly object _lock = new();
    private DateTimeOffset _lastFetchedUtc = DateTimeOffset.MinValue;
    private BuilderGuideManifest _current;

    public BuilderGuideClient(
        string cacheDir,
        string? overrideGuidesSource = null,
        TimeSpan? cacheTtl = null,
        HttpMessageHandler? customHandler = null)
    {
        Directory.CreateDirectory(cacheDir);
        _cachePath = Path.Combine(cacheDir, "guides.json");
        _ttl = cacheTtl ?? TimeSpan.FromMinutes(15);
        _overrideSource = !string.IsNullOrWhiteSpace(overrideGuidesSource)
            ? overrideGuidesSource.Trim()
            : Environment.GetEnvironmentVariable("ASH_FORGE_GUIDES_URL")?.Trim();

        _http = customHandler != null ? new HttpClient(customHandler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AshForge-Orchestrator", ForgeCatalog.OrchestratorVersion));

        _current = TryLoadDiskCache() ?? LoadEmbeddedDefault();
    }

    public BuilderGuideManifest Current
    {
        get { lock (_lock) return _current; }
    }

    public async Task<BuilderGuideManifest> GetGuidesAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (!forceRefresh && (DateTimeOffset.UtcNow - _lastFetchedUtc) < _ttl)
                return _current;
        }

        BuilderGuideManifest? loaded = null;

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
            loaded = await TryFetchUrlAsync(PrimaryGuidesUrl, ct)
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

        var fallback = TryLoadDiskCache() ?? LoadEmbeddedDefault();
        lock (_lock)
        {
            _current = fallback;
            _lastFetchedUtc = DateTimeOffset.UtcNow;
            return _current;
        }
    }

    private async Task<BuilderGuideManifest?> TryFetchUrlAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct);
            string sha = ComputeSha256Short(json);
            return TryParseAndSanitize(json, $"github:ash-forge/ash-forge@main (sha256:{sha})");
        }
        catch { return null; }
    }

    private async Task<BuilderGuideManifest?> TryFetchGitHubContentsApiAsync(CancellationToken ct)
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
        catch { return null; }
    }

    public static BuilderGuideManifest? TryParseAndSanitize(string json, string sourceLabel)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var raw = JsonSerializer.Deserialize<BuilderGuideManifest>(json, ReadJsonOpts);
            if (raw == null || raw.Tracks == null || raw.Tracks.Count == 0)
                return null;

            var cleanTracks = new List<BuilderTrack>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var t in raw.Tracks)
            {
                if (string.IsNullOrWhiteSpace(t.Id) || !SafeIdRegex.IsMatch(t.Id)) continue;
                if (string.IsNullOrWhiteSpace(t.StudioId) || !SafeIdRegex.IsMatch(t.StudioId)) continue;
                if (!seen.Add(t.Id)) continue;
                if (t.Steps == null || t.Steps.Count == 0 || t.DataRecipe == null || t.StarterPreset == null) continue;

                string accent = !string.IsNullOrWhiteSpace(t.AccentHex) && SafeHexColorRegex.IsMatch(t.AccentHex)
                    ? t.AccentHex
                    : "#8B5CF6";

                var cleanSteps = t.Steps
                    .Where(s => !string.IsNullOrWhiteSpace(s.Id) && SafeIdRegex.IsMatch(s.Id) && !string.IsNullOrWhiteSpace(s.Title))
                    .OrderBy(s => s.StepNumber)
                    .ToList();
                if (cleanSteps.Count == 0) continue;

                cleanTracks.Add(t with
                {
                    AccentHex = accent,
                    Steps = cleanSteps,
                    CommonMistakes = t.CommonMistakes ?? []
                });
            }

            if (cleanTracks.Count == 0) return null;

            string guidesUrl = !string.IsNullOrWhiteSpace(raw.GuidesUrl) && raw.GuidesUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                ? raw.GuidesUrl
                : GitHubBrowseUrl;

            return new BuilderGuideManifest(
                SchemaVersion: string.IsNullOrWhiteSpace(raw.SchemaVersion) ? "1.0" : raw.SchemaVersion,
                UpdatedAtUtc: raw.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : raw.UpdatedAtUtc,
                GuidesUrl: guidesUrl,
                Headline: string.IsNullOrWhiteSpace(raw.Headline) ? "Build Your Own AI Models & Weights" : raw.Headline,
                Intro: raw.Intro ?? "",
                Tracks: cleanTracks,
                Glossary: raw.Glossary ?? [],
                Source: sourceLabel);
        }
        catch
        {
            return null;
        }
    }

    public static BuilderGuideManifest LoadEmbeddedDefault()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("AshForge.Core.guides.json");
            if (stream != null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var parsed = TryParseAndSanitize(reader.ReadToEnd(), "built-in");
                if (parsed != null) return parsed;
            }
        }
        catch { }

        return new BuilderGuideManifest(
            SchemaVersion: "1.0",
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            GuidesUrl: GitHubBrowseUrl,
            Headline: "Build Your Own AI Models & Weights From the Ground Up",
            Intro: "Pick a creation studio below to follow a 5-step guided build.",
            Tracks: [],
            Glossary: [],
            Source: "built-in-empty");
    }

    private BuilderGuideManifest? TryLoadDiskCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return null;
            return TryParseAndSanitize(File.ReadAllText(_cachePath, Encoding.UTF8), "disk-cache");
        }
        catch { return null; }
    }

    private void TryWriteDiskCache(BuilderGuideManifest manifest)
    {
        try
        {
            string tmp = $"{_cachePath}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, WriteJsonOpts), Encoding.UTF8);
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch { }
    }

    private static string ComputeSha256Short(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    public void Dispose() => _http.Dispose();
}
