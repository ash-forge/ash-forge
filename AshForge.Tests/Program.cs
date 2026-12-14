// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AshForge.Core;

namespace AshForge.Tests;

public static class TestRunner
{
    private static int _passed;
    private static int _failed;

    public static int Main()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ash_forge_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            RunTest("CatalogDefinitionsGlobMatchingAndSemVer", TestCatalogAndSemVer);
            RunTest("Sha256SumsParserAndMismatchRejection", () => TestSha256Verification(tempRoot));
            RunTest("ZipSlipPathTraversalBlocked", () => TestZipSlipBlocked(tempRoot));
            RunTest("AtomicInstallUpgradePreservesPrefsAndUninstall", () => TestAtomicInstallUpgradeUninstall(tempRoot));
            RunTest("LocalBuildLinkAndNeverDeletesUserSourceDir", () => TestLocalLinkAndSafeUnlink(tempRoot));
            RunTest("EmbeddedWebHubApiServerAndAuthGuard", () => TestApiServerAsync(tempRoot).GetAwaiter().GetResult());
            RunTest("CatalogManifestDynamicStudiosSanitizationAndSelfUpdate", () => TestCatalogManifestAndSelfUpdateAsync(tempRoot).GetAwaiter().GetResult());
            RunTest("BuilderGuidesParsingSanitizationAndEmbeddedDefault", () => TestBuilderGuidesAsync(tempRoot).GetAwaiter().GetResult());
            RunTest("HardwareAdvisorAndTrackReadinessEvaluation", () => TestHardwareAdvisor(tempRoot));
            RunTest("GuideChecklistProgressPersistenceAndApiEndpoints", () => TestGuideProgressAndApiAsync(tempRoot).GetAwaiter().GetResult());
            RunTest("WeightsBridgeGgufAndSafeTensorsZeroCopyHeaderInspection", () => TestWeightsHeaderInspection(tempRoot));
            RunTest("WeightsBridgeSha256DeployToHavenAndTraversalGuard", () => TestWeightsDeployToHaven(tempRoot));
            RunTest("WeightsBridgeRestApiEndpointsAndConfigPersistence", () => TestWeightsApiServerAsync(tempRoot).GetAwaiter().GetResult());
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        Console.WriteLine();
        Console.WriteLine($"AshForge.Tests Summary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"  [FAIL] {name}: {ex.Message}\n{ex.StackTrace}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException($"Assertion failed: {msg}");
    }

    private static void TestCatalogAndSemVer()
    {
        Assert(ForgeCatalog.DefaultApps.Count == 4, $"Expected 4 studios, got {ForgeCatalog.DefaultApps.Count}");
        Assert(ForgeCatalog.FindById("vocal-forge") != null, "Missing vocal-forge");
        Assert(ForgeCatalog.FindById("diffusion-forge") != null, "Missing diffusion-forge");
        Assert(ForgeCatalog.FindById("lora-forge") != null, "Missing lora-forge");
        Assert(ForgeCatalog.FindById("mind-forge") != null, "Missing mind-forge");
        Assert(ForgeCatalog.FindById("model-studio-ide")?.Id == "mind-forge", "Legacy model-studio-ide alias failed");

        Assert(ForgeCatalog.IsNewerVersion("v0.2.9", "v0.3.0"), "Expected v0.3.0 > v0.2.9");
        Assert(!ForgeCatalog.IsNewerVersion("v0.3.0", "0.3.0"), "Expected v0.3.0 == 0.3.0");
        Assert(!ForgeCatalog.IsNewerVersion("v2.0.0", "v1.9.5"), "Expected v1.9.5 < v2.0.0");

        Assert(ForgeCatalog.MatchesGlob("VocalForge-v0.3.0-win-x64.zip", "VocalForge-*-win-x64.zip"), "Glob match failed");
        Assert(!ForgeCatalog.MatchesGlob("VocalForge-v0.3.0-linux-x64.zip", "VocalForge-*-win-x64.zip"), "Glob false positive");
    }

    private static void TestSha256Verification(string tempRoot)
    {
        string sumsText = """
            # Sample checksums
            0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  VocalForge-v0.3.0-win-x64.zip
            fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210 *LoraForge-v0.4.4-win-x64.zip
            """;
        var parsed = GitHubReleaseClient.ParseSha256SumsText(sumsText);
        Assert(parsed.Count == 2, $"Expected 2 parsed checksums, got {parsed.Count}");
        Assert(parsed["VocalForge-v0.3.0-win-x64.zip"].StartsWith("012345"), "Checksum parse mismatch");

        string zipPath = Path.Combine(tempRoot, "fake_vocal.zip");
        CreateSimpleZip(zipPath, ("VocalForge.exe", "stub-v1"), ("vocal-forge.exe", "cli-v1"));

        var installer = new ForgeInstaller(Path.Combine(tempRoot, "sha_root"));
        var app = ForgeCatalog.FindById("vocal-forge")!;

        // Wrong SHA-256 must abort BEFORE extraction
        var bad = installer.InstallFromLocalArchive(app, zipPath, "v0.3.0", "VocalForge-v0.3.0-win-x64.zip",
            expectedSha256: new string('a', 64));
        Assert(!bad.Success && bad.Message.Contains("FAILED", StringComparison.OrdinalIgnoreCase), "Tampered SHA-256 should fail");
        Assert(installer.GetInstalled("vocal-forge") == null, "Failed SHA-256 install must not register app");

        // Exact SHA-256 must succeed and set Sha256Verified=true
        string realSha = ForgeInstaller.ComputeFileSha256(zipPath);
        var ok = installer.InstallFromLocalArchive(app, zipPath, "v0.3.0", "VocalForge-v0.3.0-win-x64.zip", expectedSha256: realSha);
        Assert(ok.Success && ok.Sha256Verified, $"Verified install failed: {ok.Message}");
    }

    private static void TestZipSlipBlocked(string tempRoot)
    {
        string evilZip = Path.Combine(tempRoot, "evil_slip.zip");
        using (var fs = File.Create(evilZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../escaped_evil.txt");
            using var w = new StreamWriter(entry.Open());
            w.Write("owned");
        }

        string dest = Path.Combine(tempRoot, "safe_out", "sub");
        bool blocked = false;
        try
        {
            ForgeInstaller.ExtractArchiveSafe(evilZip, dest);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("Zip-Slip", StringComparison.OrdinalIgnoreCase))
        {
            blocked = true;
        }
        Assert(blocked, "Zip-Slip traversal was not blocked!");
        Assert(!File.Exists(Path.Combine(tempRoot, "escaped_evil.txt")), "Escaped file should never exist");
    }

    private static void TestAtomicInstallUpgradeUninstall(string tempRoot)
    {
        var installer = new ForgeInstaller(Path.Combine(tempRoot, "atomic_root"));
        var app = ForgeCatalog.FindById("vocal-forge")!;

        string v1Zip = Path.Combine(tempRoot, "vf_v020.zip");
        CreateSimpleZip(v1Zip, ("VocalForge-v0.2.0/VocalForge.exe", "desktop-v020"), ("VocalForge-v0.2.0/vocal-forge.exe", "cli-v020"));

        var r1 = installer.InstallFromLocalArchive(app, v1Zip, "v0.2.0");
        Assert(r1.Success && r1.Record != null, "Initial install failed");
        Assert(File.Exists(Path.Combine(r1.InstallDir, "VocalForge.exe")), "Single-root zip flattening failed");

        // Set user preferences: Both mode + custom port 18945
        installer.UpdateAppPreferences("vocal-forge", ForgeLaunchMode.Both, 18945, "127.0.0.1");

        // Upgrade to v0.3.0 -> must preserve user preferences and atomically replace binary contents
        string v2Zip = Path.Combine(tempRoot, "vf_v030.zip");
        CreateSimpleZip(v2Zip, ("VocalForge.exe", "desktop-v030"), ("vocal-forge.exe", "cli-v030"));
        var r2 = installer.InstallFromLocalArchive(app, v2Zip, "v0.3.0");
        Assert(r2.Success && r2.Record != null, "Upgrade install failed");
        Assert(r2.Record!.InstalledVersion == "v0.3.0", "Version did not update");
        Assert(r2.Record.PreferredMode == ForgeLaunchMode.Both && r2.Record.CustomWebPort == 18945, "User launch prefs lost on upgrade");
        Assert(File.ReadAllText(Path.Combine(r2.InstallDir, "VocalForge.exe")) == "desktop-v030", "Binary content not atomically updated");

        // Uninstall removes managed folder and state entry
        Assert(installer.Uninstall("vocal-forge"), "Uninstall returned false");
        Assert(installer.GetInstalled("vocal-forge") == null, "App still present after uninstall");
        Assert(!Directory.Exists(r2.InstallDir), "Managed install directory was not removed");
    }

    private static void TestLocalLinkAndSafeUnlink(string tempRoot)
    {
        string userDevDir = Path.Combine(tempRoot, "user_diffusion_dev");
        Directory.CreateDirectory(userDevDir);
        File.WriteAllText(Path.Combine(userDevDir, "DiffusionForge.exe"), "dev-desktop");
        File.WriteAllText(Path.Combine(userDevDir, "diffusion-forge.exe"), "dev-cli");

        var installer = new ForgeInstaller(Path.Combine(tempRoot, "link_root"));
        var app = ForgeCatalog.FindById("diffusion-forge")!;

        var res = installer.LinkLocalDirectory(app, userDevDir, "dev-main");
        Assert(res.Success && res.Record != null && res.Record.IsLinkedLocal, $"LinkLocalDirectory failed: {res.Message}");
        Assert(res.Record!.DesktopExecutablePath != null && res.Record.WebExecutablePath != null, "Failed to discover linked executables");

        // Uninstalling a linked local folder must NEVER delete the user's source/dev directory!
        Assert(installer.Uninstall("diffusion-forge"), "Unlink failed");
        Assert(Directory.Exists(userDevDir) && File.Exists(Path.Combine(userDevDir, "DiffusionForge.exe")),
            "CRITICAL: Unlinking deleted the user's local directory!");
    }

    private static async Task TestApiServerAsync(string tempRoot)
    {
        string stubDir = Path.Combine(tempRoot, "api_stub_studio");
        Directory.CreateDirectory(stubDir);
        File.WriteAllText(Path.Combine(stubDir, "VocalForge.exe"), "stub");
        File.WriteAllText(Path.Combine(stubDir, "vocal-forge.exe"), "stub");

        // Offline stub handler so tests run instantaneously without hitting GitHub API
        using var orch = new ForgeOrchestrator(Path.Combine(tempRoot, "api_root"), new OfflineStubHandler(), customCatalogHandler: new OfflineStubHandler());
        const string secret = "ash-forge-test-secret";
        await using var server = new AshForgeApiServer(orch, "127.0.0.1", 0, secret);
        server.Start();

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        // Embedded HTML & /api/health accessible without key
        string html = await http.GetStringAsync("/");
        Assert(html.Contains("Ash Forge Orchestrator", StringComparison.Ordinal), "Embedded Web Hub HTML missing title");

        string health = await http.GetStringAsync("/api/health");
        Assert(health.Contains("\"ok\":true", StringComparison.Ordinal), "/api/health invalid");

        // Protected endpoint fails closed with 401
        using var unauth = await http.GetAsync("/api/status");
        Assert(unauth.StatusCode == HttpStatusCode.Unauthorized, $"Expected 401 without API key, got {unauth.StatusCode}");

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        // Link, update prefs, read status, and unlink via REST API
        using var linkResp = await http.PostAsync("/api/apps/link", new StringContent(
            JsonSerializer.Serialize(new { app_id = "vocal-forge", directory = stubDir, version = "v0.3.0-dev" }),
            Encoding.UTF8, "application/json"));
        linkResp.EnsureSuccessStatusCode();

        using var prefResp = await http.PostAsync("/api/apps/prefs", new StringContent(
            JsonSerializer.Serialize(new { app_id = "vocal-forge", mode = "Both", port = 18941 }),
            Encoding.UTF8, "application/json"));
        prefResp.EnsureSuccessStatusCode();

        using var statusDoc = JsonDocument.Parse(await http.GetStringAsync("/api/status"));
        var apps = statusDoc.RootElement.GetProperty("apps");
        Assert(apps.GetArrayLength() == 4, "Expected 4 catalog apps in /api/status");
        var vf = apps.EnumerateArray().First(a => a.GetProperty("App").GetProperty("Id").GetString() == "vocal-forge");
        Assert(vf.GetProperty("IsInstalled").GetBoolean(), "vocal-forge should report installed");
        Assert(vf.GetProperty("Installed").GetProperty("PreferredMode").GetString() == "Both", "PreferredMode not persisted");

        using var manifestDoc = JsonDocument.Parse(await http.GetStringAsync("/api/manifest"));
        Assert(manifestDoc.RootElement.GetProperty("ok").GetBoolean() &&
               manifestDoc.RootElement.GetProperty("manifest").GetProperty("Apps").GetArrayLength() == 4,
            "/api/manifest did not return catalog manifest");

        using var uninstResp = await http.PostAsync("/api/apps/uninstall", new StringContent(
            JsonSerializer.Serialize(new { app_id = "vocal-forge" }), Encoding.UTF8, "application/json"));
        uninstResp.EnsureSuccessStatusCode();
    }

    private static async Task TestCatalogManifestAndSelfUpdateAsync(string tempRoot)
    {
        // Verify real repo catalog.json parses cleanly (4 available studios + 2 coming-soon roadmap studios)
        string repoCatalog = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "catalog.json"));
        if (File.Exists(repoCatalog))
        {
            var parsedRepo = CatalogManifestClient.TryParseAndSanitize(File.ReadAllText(repoCatalog), "repo");
            Assert(parsedRepo != null && parsedRepo.Apps.Count >= 6, $"Repo catalog.json failed validation (got {parsedRepo?.Apps.Count ?? 0})");
            Assert(parsedRepo!.Apps.Any(a => a.Id == "musical-forge" && a.Status == "coming-soon"), "Missing musical-forge roadmap entry");
            Assert(parsedRepo.Apps.Any(a => a.Id == "video-forge" && a.Status == "coming-soon"), "Missing video-forge roadmap entry");
        }

        // Write a custom catalog file that adds a brand-new 5th studio (musical-forge), a malicious traversal ID (../evil), and newer orchestrator v1.2.0
        string customCat = Path.Combine(tempRoot, "custom_catalog.json");
        File.WriteAllText(customCat, """
        {
          "schemaVersion": "1.0",
          "updatedAtUtc": "2026-12-14T20:00:00Z",
          "catalogUrl": "https://ash-forge.com/catalog.json",
          "orchestrator": {
            "repo": "ash-forge/ash-forge",
            "latestVersion": "v9.9.0",
            "notes": "Self-update test release"
          },
          "apps": [
            {
              "id": "../evil",
              "name": "Evil Studio",
              "tagline": "Blocked",
              "description": "Should be rejected by SafeIdRegex",
              "category": "Bad",
              "icon": "X",
              "accentHex": "#FF0000",
              "githubRepo": "bad/repo",
              "license": "MIT",
              "desktopExeWindows": "../../cmd.exe",
              "webExeWindows": "x.exe",
              "webExeLinux": "x",
              "webServeArgsTemplate": "",
              "defaultWebPort": 18999,
              "healthPath": "/health",
              "supportsDesktop": true,
              "supportsWeb": false,
              "windowsAssetPatterns": ["*.zip"],
              "linuxAssetPatterns": ["*.zip"],
              "websiteUrl": "https://ash-forge.com",
              "tags": []
            },
            {
              "id": "musical-forge",
              "name": "Musical Forge",
              "tagline": "From-Scratch Music & Stem Model Studio",
              "description": "Dynamic studio loaded purely from catalog.json without recompiling Ash Forge!",
              "category": "Music Foundry",
              "icon": "🎵",
              "accentHex": "#EC4899",
              "githubRepo": "ash-forge/musical-forge",
              "license": "AGPLv3",
              "status": "available",
              "latestVersionHint": "v0.1.0",
              "desktopExeWindows": "MusicalForge.exe",
              "webExeWindows": "musical-forge.exe",
              "webExeLinux": "musical-forge",
              "webServeArgsTemplate": "serve --host {host} --port {port}",
              "defaultWebPort": 18950,
              "healthPath": "/api/health",
              "supportsDesktop": true,
              "supportsWeb": true,
              "windowsAssetPatterns": ["MusicalForge-*-win-x64.zip"],
              "linuxAssetPatterns": ["MusicalForge-*-linux-x64.zip"],
              "websiteUrl": "https://ash-forge.com",
              "tags": ["Music", "Stems"]
            }
          ]
        }
        """, Encoding.UTF8);

        using var orch = new ForgeOrchestrator(
            Path.Combine(tempRoot, "manifest_root"),
            customGitHubHandler: new OfflineStubHandler(),
            catalogOverride: customCat);

        var statuses = await orch.GetAllStatusesAsync(refreshReleases: true);
        Assert(statuses.Count == 1 && statuses[0].App.Id == "musical-forge",
            $"Expected only sanitized dynamic studio musical-forge, got {statuses.Count}");
        Assert(statuses[0].LatestVersion == "v0.1.0", "Expected latestVersionHint fallback when GitHub offline");
        Assert(orch.FindApp("musical-forge") != null && orch.FindApp("../evil") == null, "Sanitization failed");

        var selfUpd = await orch.GetSelfUpdateStatusAsync(forceRefresh: true);
        Assert(selfUpd.UpdateAvailable && selfUpd.LatestVersion == "v9.9.0",
            $"Expected orchestrator self-update to v9.9.0, got avail={selfUpd.UpdateAvailable} latest={selfUpd.LatestVersion}");
    }

    private static async Task TestBuilderGuidesAsync(string tempRoot)
    {
        // Embedded default guides.json must load cleanly with all 4 studio tracks and glossary
        var embedded = BuilderGuideClient.LoadEmbeddedDefault();
        Assert(embedded.Tracks.Count == 4, $"Expected 4 embedded builder tracks, got {embedded.Tracks.Count}");
        Assert(embedded.Glossary.Count >= 5, $"Expected plain-English glossary items, got {embedded.Glossary.Count}");
        Assert(embedded.Tracks.All(t => t.Steps.Count == 5 && t.CommonMistakes.Count >= 2), "Each track must have 5 steps and common traps");

        // Repo guides.json must parse cleanly
        string repoGuides = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "guides.json"));
        if (File.Exists(repoGuides))
        {
            var parsedRepo = BuilderGuideClient.TryParseAndSanitize(File.ReadAllText(repoGuides), "repo");
            Assert(parsedRepo != null && parsedRepo.Tracks.Count == 4, "Repo guides.json failed validation");
        }

        // Malicious track IDs and non-GitHub guidesUrl must be sanitized
        string badJson = """
        {
          "schemaVersion": "1.0",
          "guidesUrl": "https://evil.example/guides.json",
          "headline": "Custom",
          "intro": "Intro",
          "tracks": [
            {
              "id": "../bad",
              "studioId": "vocal-forge",
              "goalLabel": "Bad",
              "shortTitle": "Bad",
              "icon": "X",
              "accentHex": "not-a-hex",
              "difficulty": "Easy",
              "estimatedTime": "5m",
              "outputArtifact": "x",
              "whatYouBuild": "x",
              "dataRecipe": { "headline": "x", "formats": "x", "sweetSpot": "x", "avoid": "x" },
              "starterPreset": { "name": "x", "summary": "x", "minRamGb": 4, "minVramGb": 0, "minDiskGb": 1, "cpuFriendly": true },
              "steps": [{ "stepNumber": 1, "id": "s1", "title": "T", "summary": "S", "proTip": "P" }],
              "commonMistakes": [],
              "whereToRun": "Haven"
            },
            {
              "id": "music-starter",
              "studioId": "musical-forge",
              "goalLabel": "Build My First Music Model",
              "shortTitle": "First Music Model",
              "icon": "🎵",
              "accentHex": "invalid",
              "difficulty": "Beginner",
              "estimatedTime": "20m",
              "outputArtifact": ".gguf",
              "whatYouBuild": "Custom music weights",
              "dataRecipe": { "headline": "10 tracks", "formats": ".wav", "sweetSpot": "clean", "avoid": "clipped" },
              "starterPreset": { "name": "Starter", "summary": "Safe", "minRamGb": 8, "minVramGb": 0, "minDiskGb": 4, "cpuFriendly": true },
              "steps": [{ "stepNumber": 1, "id": "install-step", "title": "Install", "summary": "Install it", "proTip": "Tip" }],
              "commonMistakes": [],
              "whereToRun": "Haven"
            }
          ],
          "glossary": []
        }
        """;
        string overrideFile = Path.Combine(tempRoot, "custom_guides.json");
        File.WriteAllText(overrideFile, badJson, Encoding.UTF8);

        using var client = new BuilderGuideClient(Path.Combine(tempRoot, "g_cache"), overrideFile, customHandler: new OfflineStubHandler());
        var loaded = await client.GetGuidesAsync(forceRefresh: true);
        Assert(loaded.Tracks.Count == 1 && loaded.Tracks[0].Id == "music-starter", "Malicious track ID was not filtered");
        Assert(loaded.Tracks[0].AccentHex == "#8B5CF6", "Invalid accent hex did not fallback safely");
        Assert(loaded.GuidesUrl == BuilderGuideClient.GitHubBrowseUrl, "Non-GitHub guidesUrl was not forced back to GitHub");
    }

    private static void TestHardwareAdvisor(string tempRoot)
    {
        var hw = HardwareAdvisor.Probe(tempRoot);
        Assert(hw.CpuCores >= 1, "CpuCores invalid");
        Assert(hw.TotalRamGb > 0, "TotalRamGb invalid");
        Assert(!string.IsNullOrWhiteSpace(hw.FriendlySummary), "FriendlySummary missing");

        var guides = BuilderGuideClient.LoadEmbeddedDefault();
        var vocalTrack = guides.Tracks.First(t => t.Id == "vocal-forge");
        var loraTrack = guides.Tracks.First(t => t.Id == "lora-forge");

        // CPU-only machine with 32 GB RAM -> vocal-forge cpu-ready, lora-forge hybrid-cloud
        var cpuPc = new HardwareProfile("Windows", "X64", 16, "AVX2", 32, 200, "C:\\", false, "CPU only", 0, false, false, "ok");
        Assert(HardwareAdvisor.EvaluateTrack(cpuPc, vocalTrack).Status == "cpu-ready", "Expected cpu-ready for vocal-forge on CPU PC");
        Assert(HardwareAdvisor.EvaluateTrack(cpuPc, loraTrack).Status == "hybrid-cloud", "Expected hybrid-cloud for lora-forge on CPU PC");

        // RTX 16 GB GPU machine -> both gpu-ready
        var gpuPc = new HardwareProfile("Windows", "X64", 16, "AVX2", 64, 500, "C:\\", true, "NVIDIA RTX 4080", 16, true, true, "ok");
        Assert(HardwareAdvisor.EvaluateTrack(gpuPc, vocalTrack).Status == "gpu-ready", "Expected gpu-ready for vocal-forge on GPU PC");
        Assert(HardwareAdvisor.EvaluateTrack(gpuPc, loraTrack).Status == "gpu-ready", "Expected gpu-ready for lora-forge on GPU PC");

        // Low disk (< 4 GB) -> low-disk warning
        var lowDiskPc = gpuPc with { FreeDiskGb = 1.5 };
        Assert(HardwareAdvisor.EvaluateTrack(lowDiskPc, vocalTrack).Status == "low-disk", "Expected low-disk warning");
    }

    private static async Task TestGuideProgressAndApiAsync(string tempRoot)
    {
        using var orch = new ForgeOrchestrator(
            Path.Combine(tempRoot, "guide_api_root"),
            customGitHubHandler: new OfflineStubHandler(),
            customCatalogHandler: new OfflineStubHandler());

        await using var server = new AshForgeApiServer(orch, "127.0.0.1", 0);
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        // GET /api/hardware
        using var hwDoc = JsonDocument.Parse(await http.GetStringAsync("/api/hardware"));
        Assert(hwDoc.RootElement.GetProperty("ok").GetBoolean() &&
               hwDoc.RootElement.GetProperty("hardware").GetProperty("CpuCores").GetInt32() >= 1,
            "/api/hardware invalid");

        // POST /api/guides/progress -> persists to state.json
        using var progResp = await http.PostAsync("/api/guides/progress", new StringContent(
            JsonSerializer.Serialize(new { track_id = "vocal-forge", step_id = "install-studio", completed = true }),
            Encoding.UTF8, "application/json"));
        progResp.EnsureSuccessStatusCode();

        // GET /api/guides reflects persisted completed step
        using var gDoc = JsonDocument.Parse(await http.GetStringAsync("/api/guides"));
        Assert(gDoc.RootElement.GetProperty("ok").GetBoolean(), "/api/guides ok=false");
        Assert(gDoc.RootElement.GetProperty("guides").GetProperty("Tracks").GetArrayLength() == 4, "/api/guides expected 4 tracks");
        var completed = gDoc.RootElement.GetProperty("completed_steps").GetProperty("vocal-forge");
        Assert(completed.GetArrayLength() == 1 && completed[0].GetString() == "install-studio", "Guide progress did not persist");

        // POST /api/guides/reset clears track progress
        using var resetResp = await http.PostAsync("/api/guides/reset", new StringContent(
            JsonSerializer.Serialize(new { track_id = "vocal-forge" }), Encoding.UTF8, "application/json"));
        resetResp.EnsureSuccessStatusCode();
        Assert(!orch.Installer.GetCompletedGuideSteps().ContainsKey("vocal-forge"), "Guide reset failed");
    }

    private static void TestWeightsHeaderInspection(string tempRoot)
    {
        string dir = Path.Combine(tempRoot, "weights_hdr");
        Directory.CreateDirectory(dir);

        // 1. Valid synthetic GGUF v3 voice checkpoint with general.architecture = "haven_voice"
        string ggufPath = Path.Combine(dir, "daniel_q8_0.gguf");
        WriteSyntheticGgufV3(ggufPath, tensorCount: 42, arch: "haven_voice");
        var g = WeightsBridge.InspectFile(ggufPath);
        Assert(g.HeaderValid && g.Format == "GGUF v3", $"GGUF parse failed: {g.HeaderSummary}");
        Assert(g.TensorCount == 42 && g.ArchitectureHint == "haven_voice", $"GGUF metadata mismatch: {g.TensorCount}/{g.ArchitectureHint}");
        Assert(g.Modality == "voice", $"Expected voice modality, got {g.Modality}");

        // 2. Valid synthetic SafeTensors LoRA file
        string loraPath = Path.Combine(dir, "cyberpunk_style.safetensors");
        WriteSyntheticSafeTensors(loraPath,
            """{"__metadata__":{"ss_network_module":"networks.lora"},"unet.down.lora_down.weight":{"dtype":"F16","shape":[16,128],"data_offsets":[0,8]}}""");
        var l = WeightsBridge.InspectFile(loraPath);
        Assert(l.HeaderValid && l.TensorCount == 1 && l.Modality == "lora", $"LoRA SafeTensors parse failed: {l.HeaderSummary} / {l.Modality}");

        // 3. Corrupted GGUF magic must report HeaderValid = false
        string badGguf = Path.Combine(dir, "corrupt.gguf");
        File.WriteAllBytes(badGguf, Encoding.ASCII.GetBytes("NOPE_NOT_A_GGUF_FILE_AT_ALL_0000"));
        var bad = WeightsBridge.InspectFile(badGguf);
        Assert(!bad.HeaderValid, "Corrupt GGUF was wrongly marked valid");
    }

    private static void TestWeightsDeployToHaven(string tempRoot)
    {
        string srcDir = Path.Combine(tempRoot, "weights_src");
        string havenDir = Path.Combine(tempRoot, "haven_models_mock");
        Directory.CreateDirectory(srcDir);

        string ggufPath = Path.Combine(srcDir, "my_voice_q8_0.gguf");
        WriteSyntheticGgufV3(ggufPath, tensorCount: 12, arch: "haven_voice");

        var res = WeightsBridge.DeployToHaven(ggufPath, havenDir);
        Assert(res.Success, $"Deploy failed: {res.Message}");
        Assert(res.Modality == "voice", $"Expected voice modality, got {res.Modality}");
        Assert(res.TargetPath.EndsWith(Path.Combine("voices", "my_voice_q8_0.gguf"), StringComparison.OrdinalIgnoreCase), $"Wrong Haven subfolder: {res.TargetPath}");
        Assert(File.Exists(res.TargetPath) && File.Exists(res.TargetPath + ".ashforge.json"), "Deployed weight or provenance sidecar missing");
        Assert(ForgeInstaller.ComputeFileSha256(res.TargetPath) == res.Sha256, "SHA-256 mismatch on deployed file");

        // Re-inspecting shows DeployedInHaven = true
        var after = WeightsBridge.InspectFile(ggufPath, havenDir);
        Assert(after.DeployedInHaven, "Expected DeployedInHaven=true after deploy");

        // Corrupt GGUF must be refused
        string badGguf = Path.Combine(srcDir, "broken.gguf");
        File.WriteAllBytes(badGguf, Encoding.ASCII.GetBytes("BADDATA12345678901234567890"));
        var badRes = WeightsBridge.DeployToHaven(badGguf, havenDir);
        Assert(!badRes.Success, "Corrupt weight file should not deploy");

        // Filename traversal guard
        bool blocked = false;
        try { WeightsBridge.SanitizeWeightFileName("../../evil.gguf"); }
        catch (InvalidDataException) { blocked = true; }
        Assert(blocked, "Weight filename traversal was not blocked");
    }

    private static async Task TestWeightsApiServerAsync(string tempRoot)
    {
        string root = Path.Combine(tempRoot, "weights_api_root");
        string havenDir = Path.Combine(tempRoot, "haven_api_models");
        using var orch = new ForgeOrchestrator(root, new OfflineStubHandler(), customCatalogHandler: new OfflineStubHandler());

        // Place a forged LoRA inside AshForge's vocal/lora workspace
        string loraWs = Path.Combine(orch.Installer.WorkspacesDir, "lora-forge");
        Directory.CreateDirectory(loraWs);
        string loraFile = Path.Combine(loraWs, "starter_style.safetensors");
        WriteSyntheticSafeTensors(loraFile,
            """{"__metadata__":{"ss_network_module":"networks.lora"},"block.lora_up.weight":{"dtype":"F16","shape":[8,8],"data_offsets":[0,8]}}""");

        await using var server = new AshForgeApiServer(orch, "127.0.0.1", 0);
        server.Start();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        // Configure custom Haven models dir
        using var cfgResp = await http.PostAsync("/api/haven/config", new StringContent(
            JsonSerializer.Serialize(new { models_dir = havenDir, server_url = "http://127.0.0.1:19999" }),
            Encoding.UTF8, "application/json"));
        cfgResp.EnsureSuccessStatusCode();

        // Scan weights via GET /api/weights
        using var wDoc = JsonDocument.Parse(await http.GetStringAsync("/api/weights"));
        Assert(wDoc.RootElement.GetProperty("ok").GetBoolean(), "/api/weights ok=false");
        Assert(wDoc.RootElement.GetProperty("weights").GetArrayLength() == 1, "Expected 1 forged weight discovered");

        // Deploy via POST /api/weights/deploy
        using var depResp = await http.PostAsync("/api/weights/deploy", new StringContent(
            JsonSerializer.Serialize(new { file_path = loraFile }), Encoding.UTF8, "application/json"));
        depResp.EnsureSuccessStatusCode();

        // Verify Haven status now counts 1 deployed LoRA
        using var hDoc = JsonDocument.Parse(await http.GetStringAsync("/api/haven/status"));
        int loraCount = hDoc.RootElement.GetProperty("haven").GetProperty("DeployedCountsByModality").GetProperty("lora").GetInt32();
        Assert(loraCount == 1, $"Expected 1 deployed LoRA in Haven, got {loraCount}");
    }

    private static void WriteSyntheticGgufV3(string path, ulong tensorCount, string arch)
    {
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);
        bw.Write(Encoding.ASCII.GetBytes("GGUF"));
        bw.Write((uint)3);
        bw.Write(tensorCount);
        bw.Write((ulong)1); // 1 KV pair
        byte[] keyBytes = Encoding.UTF8.GetBytes("general.architecture");
        bw.Write((ulong)keyBytes.Length);
        bw.Write(keyBytes);
        bw.Write((uint)8); // GGUF_TYPE_STRING
        byte[] valBytes = Encoding.UTF8.GetBytes(arch);
        bw.Write((ulong)valBytes.Length);
        bw.Write(valBytes);
        bw.Write(new byte[32]);
    }

    private static void WriteSyntheticSafeTensors(string path, string headerJson)
    {
        byte[] jsonBytes = Encoding.UTF8.GetBytes(headerJson);
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write((ulong)jsonBytes.Length);
        bw.Write(jsonBytes);
        bw.Write(new byte[16]); // dummy tensor payload
    }

    private static void CreateSimpleZip(string zipPath, params (string EntryName, string Content)[] files)
    {
        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            var e = zip.CreateEntry(name);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(content);
        }
    }

    private sealed class OfflineStubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
