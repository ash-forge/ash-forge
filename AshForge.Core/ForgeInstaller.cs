// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AshForge.Core;

/// <summary>
/// Hardened installer, updater, and local-folder linker for Ash Forge studios.
/// Implements mandatory SHA-256 verification (when SHA256SUMS.txt is published),
/// Zip-Slip path traversal protection, atomic staging swap, and automatic .old rollback.
/// </summary>
public sealed class ForgeInstaller
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _stateLock = new();

    public string RootDir { get; }
    public string AppsDir => Path.Combine(RootDir, "apps");
    public string DownloadsDir => Path.Combine(RootDir, "downloads");
    public string WorkspacesDir => Path.Combine(RootDir, "workspaces");
    public string StatePath => Path.Combine(RootDir, "state.json");

    public ForgeInstaller(string? rootDir = null)
    {
        RootDir = string.IsNullOrWhiteSpace(rootDir)
            ? GetDefaultRootDir()
            : Path.GetFullPath(rootDir);

        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(AppsDir);
        Directory.CreateDirectory(DownloadsDir);
        Directory.CreateDirectory(WorkspacesDir);
    }

    public static string GetDefaultRootDir()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(baseDir, "AshForge");
    }

    public AshForgeStateFile LoadState()
    {
        lock (_stateLock)
        {
            if (!File.Exists(StatePath))
            {
                return new AshForgeStateFile
                {
                    DefaultWorkspaceDir = WorkspacesDir,
                    DefaultBindHost = "127.0.0.1"
                };
            }
            try
            {
                var st = JsonSerializer.Deserialize<AshForgeStateFile>(File.ReadAllText(StatePath, Encoding.UTF8))
                    ?? new AshForgeStateFile();
                if (string.IsNullOrWhiteSpace(st.DefaultWorkspaceDir))
                    st.DefaultWorkspaceDir = WorkspacesDir;
                if (string.IsNullOrWhiteSpace(st.DefaultBindHost))
                    st.DefaultBindHost = "127.0.0.1";
                return st;
            }
            catch
            {
                return new AshForgeStateFile { DefaultWorkspaceDir = WorkspacesDir, DefaultBindHost = "127.0.0.1" };
            }
        }
    }

    public void SaveState(AshForgeStateFile state)
    {
        lock (_stateLock)
        {
            string tmp = $"{StatePath}.tmp.{Guid.NewGuid():N}";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts), Encoding.UTF8);
            File.Move(tmp, StatePath, overwrite: true);
        }
    }

    public InstalledAppRecord? GetInstalled(string appId)
    {
        var state = LoadState();
        if (!state.InstalledApps.TryGetValue(appId, out var rec))
            return null;
        if (string.IsNullOrWhiteSpace(rec.InstallDir) || !Directory.Exists(rec.InstallDir))
            return null;
        return rec;
    }

    public InstalledAppRecord UpdateAppPreferences(
        string appId,
        ForgeLaunchMode? preferredMode = null,
        int? customWebPort = null,
        string? webBindHost = null)
    {
        var state = LoadState();
        if (!state.InstalledApps.TryGetValue(appId, out var rec))
            throw new InvalidOperationException($"Studio '{appId}' is not installed.");

        if (preferredMode.HasValue) rec.PreferredMode = preferredMode.Value;
        if (customWebPort.HasValue && customWebPort.Value is >= 1024 and <= 65535) rec.CustomWebPort = customWebPort.Value;
        if (!string.IsNullOrWhiteSpace(webBindHost)) rec.WebBindHost = webBindHost.Trim();
        rec.UpdatedAtUtc = DateTimeOffset.UtcNow;
        SaveState(state);
        return rec;
    }

    public async Task<InstallResult> InstallOrUpdateFromReleaseAsync(
        ForgeAppDefinition app,
        GitHubReleaseClient ghClient,
        Action<InstallProgressEvent>? onProgress = null,
        Action? stopBeforeSwap = null,
        CancellationToken ct = default)
    {
        onProgress?.Invoke(new(app.Id, "resolve", 5, $"Fetching latest release for {app.GitHubRepo}..."));
        var release = await ghClient.GetLatestReleaseAsync(app.GitHubRepo, forceRefresh: true, ct);
        if (release == null)
        {
            return new InstallResult(false, app.Id, "", "", false, null,
                $"No published GitHub release found for {app.GitHubRepo}. You can link a local build folder instead.");
        }

        var asset = ForgeCatalog.PickPlatformAsset(app, release);
        if (asset == null)
        {
            return new InstallResult(false, app.Id, release.TagName, "", false, null,
                $"Release {release.TagName} has no compatible portable archive for this OS.");
        }

        onProgress?.Invoke(new(app.Id, "checksums", 12, $"Checking SHA256SUMS.txt for {release.TagName}..."));
        var sums = await ghClient.FetchSha256SumsAsync(release, ct);
        string? expectedSha = sums.TryGetValue(asset.Name, out var h) ? h : null;

        string archivePath = Path.Combine(DownloadsDir, $"{app.Id}_{ForgeCatalog.NormalizeVersion(release.TagName)}_{asset.Name}");
        onProgress?.Invoke(new(app.Id, "download", 18, $"Downloading {asset.Name} ({asset.SizeBytes / (1024.0 * 1024.0):F1} MB)..."));

        await ghClient.DownloadFileAsync(asset.DownloadUrl, archivePath, (done, total) =>
        {
            double frac = total > 0 ? Math.Clamp((double)done / total, 0.0, 1.0) : 0.5;
            double pct = 18.0 + frac * 54.0;
            onProgress?.Invoke(new(app.Id, "download", pct,
                total > 0
                    ? $"Downloading {asset.Name}: {done / (1024.0 * 1024.0):F1} / {total / (1024.0 * 1024.0):F1} MB"
                    : $"Downloading {asset.Name}: {done / (1024.0 * 1024.0):F1} MB"));
        }, ct);

        return InstallFromLocalArchive(app, archivePath, release.TagName, asset.Name, expectedSha, onProgress, stopBeforeSwap, ct);
    }

    public InstallResult InstallFromLocalArchive(
        ForgeAppDefinition app,
        string archivePath,
        string versionTag,
        string? assetName = null,
        string? expectedSha256 = null,
        Action<InstallProgressEvent>? onProgress = null,
        Action? stopBeforeSwap = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Archive file not found.", archivePath);

        onProgress?.Invoke(new(app.Id, "verify", 74, "Computing SHA-256 digest..."));
        string actualSha = ComputeFileSha256(archivePath);
        bool shaVerified = false;
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            if (!actualSha.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new InstallResult(false, app.Id, versionTag, "", false, actualSha,
                    $"SHA-256 verification FAILED! Expected {expectedSha256[..12]}..., got {actualSha[..12]}.... Aborted.");
            }
            shaVerified = true;
            onProgress?.Invoke(new(app.Id, "verify", 78, $"SHA-256 verified ({actualSha[..12]}...)."));
        }

        string appRoot = Path.Combine(AppsDir, app.Id);
        string currentDir = Path.Combine(appRoot, "current");
        string backupDir = Path.Combine(appRoot, ".old");
        string stageDir = Path.Combine(appRoot, $".stage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appRoot);

        try
        {
            onProgress?.Invoke(new(app.Id, "extract", 82, $"Extracting {Path.GetFileName(archivePath)} with Zip-Slip guard..."));
            ExtractArchiveSafe(archivePath, stageDir, ct);
            FlattenSingleRootDirectory(stageDir);

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                EnsureUnixExecutablePermissions(stageDir, app);

            onProgress?.Invoke(new(app.Id, "swap", 92, "Performing atomic install swap..."));
            stopBeforeSwap?.Invoke();

            bool hadExisting = Directory.Exists(currentDir);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, recursive: true);

            if (hadExisting)
                Directory.Move(currentDir, backupDir);

            try
            {
                Directory.Move(stageDir, currentDir);
            }
            catch
            {
                // Automatic rollback if moving staged files into current fails
                if (hadExisting && Directory.Exists(backupDir) && !Directory.Exists(currentDir))
                    Directory.Move(backupDir, currentDir);
                throw;
            }

            // Cleanup old backup after successful swap
            if (Directory.Exists(backupDir))
                try { Directory.Delete(backupDir, recursive: true); } catch { }

            var (desktopExe, webExe) = DiscoverExecutables(currentDir, app);
            var state = LoadState();
            InstalledAppRecord? prev = state.InstalledApps.TryGetValue(app.Id, out var existing) ? existing : null;

            var record = new InstalledAppRecord
            {
                AppId = app.Id,
                InstalledVersion = versionTag,
                InstallDir = currentDir,
                IsLinkedLocal = false,
                DesktopExecutablePath = desktopExe,
                WebExecutablePath = webExe,
                AssetName = assetName ?? Path.GetFileName(archivePath),
                AssetSha256 = actualSha,
                Sha256Verified = shaVerified,
                PreferredMode = prev?.PreferredMode ?? (app.SupportsDesktop ? ForgeLaunchMode.Desktop : ForgeLaunchMode.Web),
                CustomWebPort = prev?.CustomWebPort is >= 1024 ? prev.CustomWebPort : app.DefaultWebPort,
                WebBindHost = string.IsNullOrWhiteSpace(prev?.WebBindHost) ? state.DefaultBindHost : prev.WebBindHost,
                InstalledAtUtc = prev?.InstalledAtUtc ?? DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            state.InstalledApps[app.Id] = record;
            SaveState(state);

            onProgress?.Invoke(new(app.Id, "done", 100, $"Installed {app.Name} {versionTag} cleanly."));
            return new InstallResult(true, app.Id, versionTag, currentDir, shaVerified, actualSha,
                $"Installed {app.Name} {versionTag} -> {currentDir}", record);
        }
        catch (Exception ex)
        {
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            return new InstallResult(false, app.Id, versionTag, currentDir, shaVerified, actualSha, $"Install failed: {ex.Message}");
        }
    }

    public InstallResult LinkLocalDirectory(ForgeAppDefinition app, string directoryPath, string? versionLabel = null)
    {
        string fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir))
            throw new DirectoryNotFoundException($"Directory not found: {fullDir}");

        var (desktopExe, webExe) = DiscoverExecutables(fullDir, app);
        if (desktopExe == null && webExe == null)
        {
            return new InstallResult(false, app.Id, "", fullDir, false, null,
                $"No {app.Name} executables ({app.DesktopExeWindows} / {app.WebExeWindows}) found inside {fullDir}.");
        }

        string ver = string.IsNullOrWhiteSpace(versionLabel) ? "local-dev" : versionLabel.Trim();
        var state = LoadState();
        InstalledAppRecord? prev = state.InstalledApps.TryGetValue(app.Id, out var existing) ? existing : null;

        var record = new InstalledAppRecord
        {
            AppId = app.Id,
            InstalledVersion = ver,
            InstallDir = fullDir,
            IsLinkedLocal = true,
            DesktopExecutablePath = desktopExe,
            WebExecutablePath = webExe,
            AssetName = "(linked local build)",
            Sha256Verified = false,
            PreferredMode = prev?.PreferredMode ?? (desktopExe != null ? ForgeLaunchMode.Desktop : ForgeLaunchMode.Web),
            CustomWebPort = prev?.CustomWebPort is >= 1024 ? prev.CustomWebPort : app.DefaultWebPort,
            WebBindHost = string.IsNullOrWhiteSpace(prev?.WebBindHost) ? state.DefaultBindHost : prev.WebBindHost,
            InstalledAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        state.InstalledApps[app.Id] = record;
        SaveState(state);
        return new InstallResult(true, app.Id, ver, fullDir, false, null, $"Linked {app.Name} -> {fullDir}", record);
    }

    public bool Uninstall(string appId, Action? stopBeforeRemove = null)
    {
        var state = LoadState();
        if (!state.InstalledApps.TryGetValue(appId, out var rec))
            return false;

        stopBeforeRemove?.Invoke();

        // Only delete managed directories inside AppsDir; never delete user-linked source folders!
        if (!rec.IsLinkedLocal && !string.IsNullOrWhiteSpace(rec.InstallDir))
        {
            string fullApps = Path.GetFullPath(AppsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(rec.InstallDir);
            if (fullTarget.StartsWith(fullApps, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fullTarget))
            {
                string appRoot = Path.Combine(AppsDir, appId);
                try { Directory.Delete(appRoot, recursive: true); } catch { }
            }
        }

        state.InstalledApps.Remove(appId);
        SaveState(state);
        return true;
    }

    public Dictionary<string, List<string>> GetCompletedGuideSteps()
    {
        var st = LoadState();
        var copy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (st.CompletedGuideSteps != null)
        {
            foreach (var kv in st.CompletedGuideSteps)
                copy[kv.Key] = kv.Value?.Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        }
        return copy;
    }

    public List<string> SetGuideStepCompleted(string trackId, string stepId, bool completed)
    {
        if (string.IsNullOrWhiteSpace(trackId)) throw new ArgumentException("trackId required.", nameof(trackId));
        if (string.IsNullOrWhiteSpace(stepId)) throw new ArgumentException("stepId required.", nameof(stepId));

        var st = LoadState();
        st.CompletedGuideSteps ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!st.CompletedGuideSteps.TryGetValue(trackId, out var steps) || steps == null)
        {
            steps = [];
            st.CompletedGuideSteps[trackId] = steps;
        }

        steps.RemoveAll(s => s.Equals(stepId, StringComparison.OrdinalIgnoreCase));
        if (completed)
            steps.Add(stepId.Trim());

        SaveState(st);
        return [.. steps];
    }

    public void ResetGuideProgress(string? trackId = null)
    {
        var st = LoadState();
        st.CompletedGuideSteps ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(trackId))
            st.CompletedGuideSteps.Clear();
        else
            st.CompletedGuideSteps.Remove(trackId);
        SaveState(st);
    }

    public AshForgeStateFile UpdateHavenConfig(string? havenModelsDir = null, string? havenServerUrl = null, string? addExtraScanDir = null)
    {
        var st = LoadState();
        if (!string.IsNullOrWhiteSpace(havenModelsDir))
            st.HavenModelsDir = Path.GetFullPath(havenModelsDir.Trim());
        if (!string.IsNullOrWhiteSpace(havenServerUrl))
            st.HavenServerUrl = havenServerUrl.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(addExtraScanDir))
        {
            string full = Path.GetFullPath(addExtraScanDir.Trim());
            st.ExtraWeightScanDirs ??= [];
            if (Directory.Exists(full) && !st.ExtraWeightScanDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                st.ExtraWeightScanDirs.Add(full);
        }
        SaveState(st);
        return st;
    }

    public static void ExtractArchiveSafe(string archivePath, string destinationDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDir);
        string destFull = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;

        string lower = archivePath.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                string cleanRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(cleanRel)) continue;

                string targetPath = Path.GetFullPath(Path.Combine(destinationDir, cleanRel));
                if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Zip-Slip path traversal blocked: '{entry.FullName}'");

                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(targetPath);
                }
                else
                {
                    string? parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(targetPath, overwrite: true);
                }
            }
            return;
        }

        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
        {
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var tar = new TarReader(gz);
            TarEntry? entry;
            while ((entry = tar.GetNextEntry()) != null)
            {
                ct.ThrowIfCancellationRequested();
                string cleanRel = entry.Name.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(cleanRel)) continue;

                string targetPath = Path.GetFullPath(Path.Combine(destinationDir, cleanRel));
                if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Tar-Slip path traversal blocked: '{entry.Name}'");

                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(targetPath);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    string? parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(targetPath, overwrite: true);
                }
            }
            return;
        }

        throw new NotSupportedException($"Unsupported archive format: {Path.GetExtension(archivePath)}");
    }

    private static void FlattenSingleRootDirectory(string dir)
    {
        var files = Directory.GetFiles(dir);
        var subDirs = Directory.GetDirectories(dir);
        if (files.Length == 0 && subDirs.Length == 1)
        {
            string onlyChild = subDirs[0];
            foreach (string f in Directory.GetFiles(onlyChild))
                File.Move(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
            foreach (string d in Directory.GetDirectories(onlyChild))
                Directory.Move(d, Path.Combine(dir, Path.GetFileName(d)));
            Directory.Delete(onlyChild, recursive: true);
        }
    }

    public static (string? DesktopExe, string? WebExe) DiscoverExecutables(string installDir, ForgeAppDefinition app)
    {
        string? FindFile(string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName)) return null;
            string direct = Path.Combine(installDir, targetName);
            if (File.Exists(direct)) return direct;
            try
            {
                return Directory.EnumerateFiles(installDir, targetName, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 3,
                    MatchCasing = MatchCasing.CaseInsensitive
                }).FirstOrDefault();
            }
            catch { return null; }
        }

        bool isWin = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        string? desktopExe = isWin ? FindFile(app.DesktopExeWindows) : null;
        string? webExe = isWin ? FindFile(app.WebExeWindows) : FindFile(app.WebExeLinux);

        // Fallback for portable single-exe naming variants & Mind Forge / legacy ModelStudio IDE v2.0.0 binaries
        if (isWin && desktopExe == null && app.SupportsDesktop)
        {
            try
            {
                string stem = Path.GetFileNameWithoutExtension(app.DesktopExeWindows).Split('.')[0];
                string[] fallbackGlobs = app.Id.Equals("mind-forge", StringComparison.OrdinalIgnoreCase)
                    ? [$"{stem}*.exe", "ModelStudio.App.exe", "ModelStudio*.exe"]
                    : [$"{stem}*.exe"];

                foreach (string glob in fallbackGlobs)
                {
                    desktopExe = Directory.EnumerateFiles(installDir, glob, new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        MaxRecursionDepth = 2,
                        MatchCasing = MatchCasing.CaseInsensitive
                    }).FirstOrDefault(p => !p.Equals(webExe, StringComparison.OrdinalIgnoreCase));
                    if (desktopExe != null) break;
                }
            }
            catch { }
        }

        return (desktopExe, webExe);
    }

    private static void EnsureUnixExecutablePermissions(string dir, ForgeAppDefinition app)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        string? webExe = DiscoverExecutables(dir, app).WebExe;
        if (webExe != null && File.Exists(webExe))
        {
            try
            {
                File.SetUnixFileMode(webExe,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch { }
        }
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }
}
