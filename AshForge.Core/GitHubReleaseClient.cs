// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AshForge.Core;

/// <summary>
/// Zero-dependency GitHub Releases API client with memory + disk caching and SHA256SUMS.txt parsing.
/// </summary>
public sealed class GitHubReleaseClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly TimeSpan _cacheTtl;
    private readonly ConcurrentDictionary<string, (DateTimeOffset FetchedUtc, GitHubReleaseInfo? Release)> _memCache = new(StringComparer.OrdinalIgnoreCase);

    public GitHubReleaseClient(string cacheDir, TimeSpan? cacheTtl = null, HttpMessageHandler? customHandler = null)
    {
        _cacheDir = cacheDir;
        _cacheTtl = cacheTtl ?? TimeSpan.FromMinutes(10);
        Directory.CreateDirectory(_cacheDir);

        _http = customHandler != null ? new HttpClient(customHandler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(25);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AshForge-Orchestrator", ForgeCatalog.OrchestratorVersion));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        string? token = Environment.GetEnvironmentVariable("ASH_FORGE_GITHUB_TOKEN")
                     ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    public async Task<GitHubReleaseInfo?> GetLatestReleaseAsync(string repo, bool forceRefresh = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
            return null;

        if (!forceRefresh && _memCache.TryGetValue(repo, out var mem) && (DateTimeOffset.UtcNow - mem.FetchedUtc) < _cacheTtl)
            return mem.Release;

        string diskPath = Path.Combine(_cacheDir, repo.Replace('/', '_') + ".latest.json");
        GitHubReleaseInfo? diskCached = TryReadDiskCache(diskPath, out DateTimeOffset diskTime);
        if (!forceRefresh && diskCached != null && (DateTimeOffset.UtcNow - diskTime) < _cacheTtl)
        {
            _memCache[repo] = (diskTime, diskCached);
            return diskCached;
        }

        try
        {
            using var resp = await _http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                _memCache[repo] = (DateTimeOffset.UtcNow, null);
                return null;
            }
            if (!resp.IsSuccessStatusCode)
                return diskCached;

            string json = await resp.Content.ReadAsStringAsync(ct);
            var parsed = ParseReleaseJson(repo, json);
            if (parsed != null)
            {
                _memCache[repo] = (DateTimeOffset.UtcNow, parsed);
                TryWriteDiskCache(diskPath, parsed);
            }
            return parsed;
        }
        catch
        {
            return diskCached;
        }
    }

    public async Task<Dictionary<string, string>> FetchSha256SumsAsync(GitHubReleaseInfo release, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sumAsset = release.Assets.FirstOrDefault(a =>
            a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
            a.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase));
        if (sumAsset == null) return map;

        try
        {
            string text = await _http.GetStringAsync(sumAsset.DownloadUrl, ct);
            return ParseSha256SumsText(text);
        }
        catch
        {
            return map;
        }
    }

    public static Dictionary<string, string> ParseSha256SumsText(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string hash = parts[0].Trim().ToLowerInvariant();
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) continue;
            string file = parts[^1].Trim().TrimStart('*');
            file = Path.GetFileName(file);
            if (!string.IsNullOrWhiteSpace(file))
                map[file] = hash;
        }
        return map;
    }

    public async Task DownloadFileAsync(string url, string destinationPath, Action<long, long>? onProgress = null, CancellationToken ct = default)
    {
        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmpPath = $"{destinationPath}.part.{Guid.NewGuid():N}";
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1L;

            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            {
                byte[] buffer = new byte[128 * 1024];
                long downloaded = 0;
                long lastReportTicks = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    long now = Environment.TickCount64;
                    if (now - lastReportTicks >= 250 || (total > 0 && downloaded >= total))
                    {
                        lastReportTicks = now;
                        onProgress?.Invoke(downloaded, total);
                    }
                }
            }
            File.Move(tmpPath, destinationPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public static GitHubReleaseInfo? ParseReleaseJson(string repo, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var tg) ? (tg.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(tag)) return null;

        string name = root.TryGetProperty("name", out var nm) ? (nm.GetString() ?? tag) : tag;
        string htmlUrl = root.TryGetProperty("html_url", out var hu) ? (hu.GetString() ?? $"https://github.com/{repo}/releases/latest") : $"https://github.com/{repo}/releases/latest";
        string body = root.TryGetProperty("body", out var bd) ? (bd.GetString() ?? "") : "";
        DateTimeOffset pub = root.TryGetProperty("published_at", out var pa) && DateTimeOffset.TryParse(pa.GetString(), out var parsedDate)
            ? parsedDate
            : DateTimeOffset.UtcNow;

        var assets = new List<GitHubReleaseAsset>();
        if (root.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                string aName = item.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                string aUrl = item.TryGetProperty("browser_download_url", out var au) ? (au.GetString() ?? "") : "";
                long aSize = item.TryGetProperty("size", out var asz) && asz.TryGetInt64(out long sz) ? sz : 0L;
                if (!string.IsNullOrWhiteSpace(aName) && !string.IsNullOrWhiteSpace(aUrl))
                    assets.Add(new GitHubReleaseAsset(aName, aUrl, aSize));
            }
        }

        return new GitHubReleaseInfo(repo, tag, name, htmlUrl, pub, body, assets, FromCache: false);
    }

    private GitHubReleaseInfo? TryReadDiskCache(string path, out DateTimeOffset lastWrite)
    {
        lastWrite = DateTimeOffset.MinValue;
        try
        {
            if (!File.Exists(path)) return null;
            lastWrite = File.GetLastWriteTimeUtc(path);
            var parsed = JsonSerializer.Deserialize<GitHubReleaseInfo>(File.ReadAllText(path));
            return parsed != null ? parsed with { FromCache = true } : null;
        }
        catch { return null; }
    }

    private static void TryWriteDiskCache(string path, GitHubReleaseInfo info)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(info));
        }
        catch { }
    }

    public void Dispose() => _http.Dispose();
}
