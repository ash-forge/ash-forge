// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Text.Json;

namespace AshForge.Core;

public static class Program
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        string cmd = args[0].Trim().ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        string? rootDir = GetOpt(rest, "--root");
        string? catalogUrl = GetOpt(rest, "--catalog");

        using var orch = new ForgeOrchestrator(rootDir, catalogOverride: catalogUrl);

        try
        {
            return cmd switch
            {
                "catalog" or "status" => await RunStatusAsync(orch, HasFlag(rest, "--refresh"), HasFlag(rest, "--json")),
                "manifest" => await RunManifestAsync(orch, HasFlag(rest, "--refresh")),
                "doctor" or "hardware" => await RunDoctorAsync(orch, HasFlag(rest, "--json")),
                "guide" or "guides" or "learn" => await RunGuideAsync(orch, rest),
                "weights" or "vault" => await RunWeightsAsync(orch, rest),
                "deploy" or "send-to-haven" => RunDeploy(orch, rest),
                "check-updates" => await RunStatusAsync(orch, refresh: true, json: HasFlag(rest, "--json")),
                "install" or "update" => await RunInstallAsync(orch, rest),
                "update-all" => await RunUpdateAllAsync(orch),
                "uninstall" => RunUninstall(orch, rest),
                "link" => await RunLinkAsync(orch, rest),
                "launch" or "start" => await RunLaunchAsync(orch, rest),
                "stop" => RunStop(orch, rest),
                "serve" => await RunServeAsync(orch, rest),
                _ => UnknownCommand(cmd)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AshForge] Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunManifestAsync(ForgeOrchestrator orch, bool refresh)
    {
        var m = await orch.Manifests.GetManifestAsync(refresh);
        Console.WriteLine(JsonSerializer.Serialize(m, PrettyJson));
        return 0;
    }

    private static async Task<int> RunDoctorAsync(ForgeOrchestrator orch, bool json)
    {
        var guides = await orch.Guides.GetGuidesAsync(false);
        var hw = orch.GetHardwareProfile(forceRefresh: true);
        var readiness = orch.EvaluateTrackReadiness(guides, forceHardwareRefresh: false);

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { hardware = hw, readiness }, PrettyJson));
            return 0;
        }

        Console.WriteLine($"Ash Forge Hardware Readiness Doctor (v{ForgeCatalog.OrchestratorVersion})");
        Console.WriteLine(new string('=', 86));
        Console.WriteLine($"OS / CPU  : {hw.OsName} ({hw.Architecture}) · {hw.CpuCores} threads ({hw.SimdLabel})");
        Console.WriteLine($"RAM / Disk: {hw.TotalRamGb:F1} GB RAM · {hw.FreeDiskGb:F1} GB free on {hw.DiskRoot}");
        Console.WriteLine($"GPU       : {hw.GpuName}" + (hw.GpuVramGb > 0 ? $" ({hw.GpuVramGb:F1} GB VRAM)" : "") + (hw.HasCuda ? " [CUDA Ready]" : ""));
        Console.WriteLine($"FFmpeg    : {(hw.HasFfmpeg ? "Detected on PATH" : "Not detected (optional; Vocal Forge decodes WAV/M4A/MP3/FLAC natively)")}");
        Console.WriteLine();
        Console.WriteLine($"Summary   : {hw.FriendlySummary}");
        Console.WriteLine(new string('-', 86));
        foreach (var t in guides.Tracks)
        {
            var r = readiness[t.Id];
            Console.WriteLine($"  {t.ShortTitle,-26} | {r.BadgeText,-28} | Studio: {t.StudioId}");
            Console.WriteLine($"     {r.Advice}");
        }
        return 0;
    }

    private static async Task<int> RunGuideAsync(ForgeOrchestrator orch, string[] args)
    {
        bool refresh = HasFlag(args, "--refresh");
        bool json = HasFlag(args, "--json");
        string? trackId = args.FirstOrDefault(a => !a.StartsWith('-'));

        var guides = await orch.Guides.GetGuidesAsync(refresh);
        var hw = orch.GetHardwareProfile(false);
        var readiness = orch.EvaluateTrackReadiness(guides, false);

        if (json)
        {
            object payload = string.IsNullOrWhiteSpace(trackId)
                ? new { guides, hardware = hw, readiness }
                : new
                {
                    track = guides.Tracks.FirstOrDefault(t => t.Id.Equals(trackId, StringComparison.OrdinalIgnoreCase) || t.StudioId.Equals(trackId, StringComparison.OrdinalIgnoreCase)),
                    hardware = hw
                };
            Console.WriteLine(JsonSerializer.Serialize(payload, PrettyJson));
            return 0;
        }

        if (string.IsNullOrWhiteSpace(trackId))
        {
            Console.WriteLine($"Ash Forge First-Time Builder Playbook  |  Source: {guides.Source}");
            Console.WriteLine(guides.Headline);
            Console.WriteLine(new string('=', 86));
            Console.WriteLine(guides.Intro);
            Console.WriteLine();
            foreach (var t in guides.Tracks)
            {
                var r = readiness[t.Id];
                Console.WriteLine($"  [{t.Id}] {t.GoalLabel}  ({t.Difficulty} · {t.EstimatedTime})");
                Console.WriteLine($"     Readiness : {r.BadgeText}");
                Console.WriteLine($"     Data Need : {t.DataRecipe.Headline}");
                Console.WriteLine($"     Output    : {t.OutputArtifact}");
                Console.WriteLine($"     Run Guide : ash-forge guide {t.Id}");
                Console.WriteLine();
            }
            return 0;
        }

        var track = guides.Tracks.FirstOrDefault(t =>
            t.Id.Equals(ForgeCatalog.NormalizeStudioId(trackId), StringComparison.OrdinalIgnoreCase) ||
            t.StudioId.Equals(ForgeCatalog.NormalizeStudioId(trackId), StringComparison.OrdinalIgnoreCase));
        if (track == null)
        {
            Console.Error.WriteLine($"Unknown builder guide '{trackId}'. Available guides: {string.Join(", ", guides.Tracks.Select(t => t.Id))}");
            return 2;
        }

        var tr = readiness[track.Id];
        Console.WriteLine($"{track.GoalLabel} ({track.ShortTitle})");
        Console.WriteLine($"Studio: {track.StudioId}  |  Difficulty: {track.Difficulty}  |  Time: {track.EstimatedTime}");
        Console.WriteLine($"Your PC: {tr.BadgeText} — {tr.Advice}");
        Console.WriteLine(new string('=', 86));
        Console.WriteLine($"WHAT YOU WILL BUILD:\n  {track.WhatYouBuild}\n  Output Weights: {track.OutputArtifact}");
        Console.WriteLine($"\nDATA RECIPE:\n  Need  : {track.DataRecipe.Headline}\n  Files : {track.DataRecipe.Formats}\n  Ideal : {track.DataRecipe.SweetSpot}\n  Avoid : {track.DataRecipe.Avoid}");
        Console.WriteLine($"\nSAFE STARTER PRESET:\n  {track.StarterPreset.Name}\n  {track.StarterPreset.Summary}");
        Console.WriteLine("\n5 STEPS FROM ZERO TO WEIGHTS:");
        foreach (var step in track.Steps)
        {
            Console.WriteLine($"  {step.StepNumber}. {step.Title}");
            Console.WriteLine($"     {step.Summary}");
            Console.WriteLine($"     Tip: {step.ProTip}");
        }
        Console.WriteLine("\nCOMMON TRAPS TO AVOID:");
        foreach (var m in track.CommonMistakes)
            Console.WriteLine($"  - {m.Trap}: {m.WhyItHurts} -> {m.HowForgePreventsIt}");
        Console.WriteLine($"\nWHERE TO RUN IT:\n  {track.WhereToRun}");
        Console.WriteLine($"\nNEXT COMMAND:\n  ash-forge install {track.StudioId} && ash-forge launch {track.StudioId}");
        return 0;
    }

    private static async Task<int> RunWeightsAsync(ForgeOrchestrator orch, string[] args)
    {
        string? extraDir = GetOpt(args, "--dir");
        bool json = HasFlag(args, "--json");
        var haven = await orch.ProbeHavenAsync();
        var weights = orch.ScanForgedWeights(extraDir);

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { haven, weights }, PrettyJson));
            return 0;
        }

        Console.WriteLine($"Ash Forge Weights Vault & Haven Bridge (v{ForgeCatalog.OrchestratorVersion})");
        Console.WriteLine($"Haven Status : {haven.StatusSummary}");
        Console.WriteLine(new string('=', 96));
        if (weights.Count == 0)
        {
            Console.WriteLine($"No .gguf or .safetensors weights discovered yet in {orch.Installer.WorkspacesDir}.");
            Console.WriteLine("Tip: Pass '--dir <folder>' to inspect weights anywhere, or 'ash-forge deploy <file>' to send directly to Haven.");
            return 0;
        }
        Console.WriteLine($"{"FILE",-32} {"MODALITY",-10} {"SIZE",-10} {"STATUS",-10} {"HEADER SUMMARY"}");
        Console.WriteLine(new string('-', 96));
        foreach (var w in weights)
        {
            string sz = w.SizeBytes >= 1024 * 1024 * 1024
                ? $"{w.SizeBytes / (1024.0 * 1024.0 * 1024.0):F2} GB"
                : $"{w.SizeBytes / (1024.0 * 1024.0):F1} MB";
            string st = w.DeployedInHaven ? "in-haven" : (w.HeaderValid ? "ready" : "invalid");
            Console.WriteLine($"{w.FileName,-32} {w.Modality,-10} {sz,-10} {st,-10} {w.HeaderSummary}");
        }
        return 0;
    }

    private static int RunDeploy(ForgeOrchestrator orch, string[] args)
    {
        string? filePath = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (string.IsNullOrWhiteSpace(filePath))
        {
            Console.Error.WriteLine("Usage: ash-forge deploy <weight-file.gguf|safetensors> [--type voice|lora|diffusion|llm|music|video] [--haven-dir <path>]");
            return 2;
        }
        var res = orch.DeployWeightToHaven(filePath, GetOpt(args, "--type"), GetOpt(args, "--haven-dir"));
        Console.WriteLine(res.Message);
        return res.Success ? 0 : 1;
    }

    private static async Task<int> RunStatusAsync(ForgeOrchestrator orch, bool refresh, bool json)
    {
        var list = await orch.GetAllStatusesAsync(refresh);
        var selfUpd = await orch.GetSelfUpdateStatusAsync(refresh);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { self_update = selfUpd, apps = list }, PrettyJson));
            return 0;
        }

        Console.WriteLine($"Ash Forge Orchestrator v{ForgeCatalog.OrchestratorVersion}  |  Catalog: {selfUpd.ManifestSource}  |  Root: {orch.Installer.RootDir}");
        if (selfUpd.UpdateAvailable)
            Console.WriteLine($"  [UPDATE AVAILABLE] Ash Forge {selfUpd.CurrentVersion} -> {selfUpd.LatestVersion} ({selfUpd.ReleaseUrl})");
        Console.WriteLine(new string('-', 96));
        Console.WriteLine($"{"ID",-18} {"INSTALLED",-14} {"LATEST",-12} {"UPDATE",-10} {"MODES",-18} {"RUNTIME"}");
        Console.WriteLine(new string('-', 96));
        foreach (var s in list)
        {
            string inst = s.IsInstalled ? (s.Installed!.IsLinkedLocal ? $"{s.Installed.InstalledVersion}*" : s.Installed.InstalledVersion) : "(not installed)";
            string latest = s.App.Status.Equals("coming-soon", StringComparison.OrdinalIgnoreCase) ? "(roadmap)" : (s.LatestVersion ?? "(unreleased)");
            string upd = s.App.Status.Equals("coming-soon", StringComparison.OrdinalIgnoreCase) ? "soon" : (s.UpdateAvailable ? "AVAILABLE" : (s.IsInstalled ? "current" : "-"));
            string modes = s.App.SupportsWeb ? "Desktop/Web/Both" : "Desktop";
            string rt = (s.Runtime.DesktopRunning, s.Runtime.WebRunning) switch
            {
                (true, true) => $"Desktop+Web ({s.Runtime.WebUrl})",
                (true, false) => $"Desktop (PID {s.Runtime.DesktopPid})",
                (false, true) => $"Web ({s.Runtime.WebUrl})",
                _ => "stopped"
            };
            Console.WriteLine($"{s.App.Id,-18} {inst,-14} {latest,-12} {upd,-10} {modes,-18} {rt}");
        }
        return 0;
    }

    private static async Task<int> RunInstallAsync(ForgeOrchestrator orch, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: ash-forge install <studio-id>  (e.g. mind-forge, vocal-forge, diffusion-forge, lora-forge)");
            return 2;
        }
        await orch.Manifests.GetManifestAsync(false);
        var app = orch.FindApp(args[0]) ?? throw new KeyNotFoundException($"Unknown studio '{args[0]}'.");
        var res = await orch.Installer.InstallOrUpdateFromReleaseAsync(
            app,
            orch.Releases,
            onProgress: ev => Console.WriteLine($"[{ev.AppId}] ({ev.Percent:F0}%) {ev.Message}"),
            stopBeforeSwap: () => orch.Stop(app.Id));

        Console.WriteLine(res.Message);
        return res.Success ? 0 : 1;
    }

    private static async Task<int> RunUpdateAllAsync(ForgeOrchestrator orch)
    {
        var results = await orch.UpdateAllInstalledAsync(ev => Console.WriteLine($"[{ev.AppId}] ({ev.Percent:F0}%) {ev.Message}"));
        if (results.Count == 0)
        {
            Console.WriteLine("All installed Ash Forge studios are already up to date.");
            return 0;
        }
        foreach (var r in results)
            Console.WriteLine($"  [{(r.Success ? "OK" : "FAIL")}] {r.AppId}: {r.Message}");
        return results.All(r => r.Success) ? 0 : 1;
    }

    private static int RunUninstall(ForgeOrchestrator orch, string[] args)
    {
        if (args.Length < 1) { Console.Error.WriteLine("Usage: ash-forge uninstall <studio-id>"); return 2; }
        bool removed = orch.Installer.Uninstall(args[0], () => orch.Stop(args[0]));
        Console.WriteLine(removed ? $"Uninstalled '{args[0]}'." : $"Studio '{args[0]}' was not installed.");
        return 0;
    }

    private static async Task<int> RunLinkAsync(ForgeOrchestrator orch, string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("Usage: ash-forge link <studio-id> <local-folder> [--version local-dev]"); return 2; }
        await orch.Manifests.GetManifestAsync(false);
        var app = orch.FindApp(args[0]) ?? throw new KeyNotFoundException($"Unknown studio '{args[0]}'.");
        var res = orch.Installer.LinkLocalDirectory(app, args[1], GetOpt(args, "--version"));
        Console.WriteLine(res.Message);
        return res.Success ? 0 : 1;
    }

    private static async Task<int> RunLaunchAsync(ForgeOrchestrator orch, string[] args)
    {
        if (args.Length < 1) { Console.Error.WriteLine("Usage: ash-forge launch <studio-id> [--mode desktop|web|both] [--port 18940] [--host 127.0.0.1]"); return 2; }
        string appId = args[0];
        string? modeStr = GetOpt(args, "--mode");
        ForgeLaunchMode? mode = Enum.TryParse<ForgeLaunchMode>(modeStr, true, out var parsed) ? parsed : null;
        int? port = int.TryParse(GetOpt(args, "--port"), out int pv) ? pv : null;
        string? host = GetOpt(args, "--host");

        var rt = orch.Launch(appId, mode, port, host);
        Console.WriteLine(JsonSerializer.Serialize(rt, PrettyJson));
        if (rt.WebRunning && !HasFlag(args, "--detach"))
        {
            Console.WriteLine($"Running {appId} Web Studio at {rt.WebUrl} — press Ctrl+C to stop...");
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
            try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
            orch.Stop(appId);
        }
        return 0;
    }

    private static int RunStop(ForgeOrchestrator orch, string[] args)
    {
        if (args.Length < 1 || args[0].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            orch.StopAll();
            Console.WriteLine("Stopped all managed Ash Forge studio processes.");
            return 0;
        }
        orch.Stop(args[0]);
        Console.WriteLine($"Stopped '{args[0]}'.");
        return 0;
    }

    private static async Task<int> RunServeAsync(ForgeOrchestrator orch, string[] args)
    {
        string host = GetOpt(args, "--host") ?? "127.0.0.1";
        int port = int.TryParse(GetOpt(args, "--port"), out int pv) ? pv : 18900;
        string? apiKey = GetOpt(args, "--api-key");

        await using var server = new AshForgeApiServer(orch, host, port, apiKey);
        server.Start();
        Console.WriteLine($"Ash Forge Orchestrator Web Hub listening on http://{server.BindAddress}:{server.Port}/ (Ctrl+C to stop)");
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
        return 0;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOpt(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private static int UnknownCommand(string cmd)
    {
        Console.Error.WriteLine($"Unknown command: '{cmd}'. Run 'ash-forge --help' for usage.");
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
Ash Forge v{ForgeCatalog.OrchestratorVersion} — Sovereign AI Creation Studio Orchestrator & Update Manager
Copyright (C) 2026 Daniel Elliott / Barrer Software (AGPLv3 OR Commercial)

Commands:
  ash-forge doctor [--json]                                    Check PC hardware readiness for building models locally
  ash-forge guide [studio-id] [--refresh] [--json]             Interactive first-time builder playbook (steps, recipes & tips)
  ash-forge weights [--dir <folder>] [--json]                  Inspect forged .gguf / .safetensors weights & Haven status
  ash-forge deploy <weight-file> [--type voice|lora|diffusion|llm]  SHA-256 verified deploy straight into HavenSuite\models
  ash-forge status [--refresh] [--json] [--catalog <url|file>] List all studios, versions & updates
  ash-forge manifest [--refresh]                               Print active remote/cached catalog.json manifest
  ash-forge check-updates                                      Refresh catalog.json & GitHub Releases across all studios
  ash-forge install <studio-id>                       Download, SHA-256 verify, and install a Forge studio
  ash-forge update <studio-id>                        Atomically update an installed studio (with .old rollback)
  ash-forge update-all                                Update all installed studios that have newer releases
  ash-forge link <studio-id> <dir> [--version tag]    Link an existing local studio folder or dev build
  ash-forge uninstall <studio-id>                     Stop and uninstall a managed Forge studio
  ash-forge launch <studio-id> [--mode desktop|web|both] [--port N] [--host 127.0.0.1]
  ash-forge stop <studio-id|all>                      Stop running managed studio processes
  ash-forge serve [--host 127.0.0.1] [--port 18900]   Launch the headless Ash Forge Orchestrator Web Hub

Studios: mind-forge, vocal-forge, diffusion-forge, lora-forge, musical-forge, video-forge
""");
    }
}
