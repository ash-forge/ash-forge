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
        Assert(ForgeCatalog.FindById("model-studio-ide") != null, "Missing model-studio-ide");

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
        using var orch = new ForgeOrchestrator(Path.Combine(tempRoot, "api_root"), new OfflineStubHandler());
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

        using var uninstResp = await http.PostAsync("/api/apps/uninstall", new StringContent(
            JsonSerializer.Serialize(new { app_id = "vocal-forge" }), Encoding.UTF8, "application/json"));
        uninstResp.EnsureSuccessStatusCode();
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
