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
            string latest = s.LatestVersion ?? "(unreleased)";
            string upd = s.UpdateAvailable ? "AVAILABLE" : (s.IsInstalled ? "current" : "-");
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
            Console.Error.WriteLine("Usage: ash-forge install <studio-id>  (e.g. vocal-forge, lora-forge, diffusion-forge, model-studio-ide)");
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

Studios: vocal-forge, diffusion-forge, lora-forge, model-studio-ide
""");
    }
}
