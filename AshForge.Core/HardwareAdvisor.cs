// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Text.RegularExpressions;

namespace AshForge.Core;

/// <summary>
/// Fast, zero-NuGet local hardware detector & plain-English readiness advisor for first-time model builders.
/// Probes CPU SIMD, RAM, free workspace disk, GPU/VRAM, and ffmpeg in ~100ms without admin rights or WMI hangs.
/// </summary>
public static class HardwareAdvisor
{
    private static readonly string[] IgnoredDisplayAdapters =
    [
        "Microsoft Basic Display",
        "Microsoft Remote Display",
        "Virtual Display",
        "Indirect Display",
        "Parsec Virtual",
        "Citrix Indirect",
        "RDPDD",
        "VMware SVGA",
        "Meta Virtual"
    ];

    public static HardwareProfile Probe(string workspaceRoot)
    {
        int cores = Environment.ProcessorCount;
        string arch = RuntimeInformation.ProcessArchitecture.ToString();
        string osName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"Windows ({Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor})"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                ? "Linux"
                : RuntimeInformation.OSDescription;

        string simd = DetectSimdLabel();
        double ramGb = Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0), 1);

        var (freeDiskGb, diskRoot) = ProbeDiskSpace(workspaceRoot);
        var (hasGpu, gpuName, gpuVramGb, hasCuda) = ProbeGpu();
        bool hasFfmpeg = ProbeExecutableExists("ffmpeg", "-version");

        string summary = BuildFriendlySummary(cores, simd, ramGb, freeDiskGb, hasGpu, gpuName, gpuVramGb, hasCuda);

        return new HardwareProfile(
            OsName: osName,
            Architecture: arch,
            CpuCores: cores,
            SimdLabel: simd,
            TotalRamGb: ramGb,
            FreeDiskGb: freeDiskGb,
            DiskRoot: diskRoot,
            HasGpu: hasGpu,
            GpuName: gpuName,
            GpuVramGb: gpuVramGb,
            HasCuda: hasCuda,
            HasFfmpeg: hasFfmpeg,
            FriendlySummary: summary);
    }

    public static TrackReadinessReport EvaluateTrack(HardwareProfile hw, BuilderTrack track)
    {
        var p = track.StarterPreset;

        if (hw.FreeDiskGb > 0 && hw.FreeDiskGb < p.MinDiskGb)
        {
            return new TrackReadinessReport(
                TrackId: track.Id,
                StudioId: track.StudioId,
                Status: "low-disk",
                BadgeText: $"Needs {p.MinDiskGb} GB Free Disk",
                Advice: $"Only {hw.FreeDiskGb:F1} GB free on {hw.DiskRoot}. Free up at least {p.MinDiskGb} GB (or point your workspace to another drive) before training.");
        }

        if (hw.HasGpu && (p.MinVramGb == 0 || hw.GpuVramGb >= p.MinVramGb || (hw.GpuVramGb == 0 && hw.HasCuda)))
        {
            string accel = hw.HasCuda ? "CUDA GPU" : "GPU";
            string vramTxt = hw.GpuVramGb > 0 ? $" ({hw.GpuVramGb:F0} GB VRAM)" : "";
            return new TrackReadinessReport(
                TrackId: track.Id,
                StudioId: track.StudioId,
                Status: "gpu-ready",
                BadgeText: $"Ready Locally ({accel})",
                Advice: $"Your {hw.GpuName}{vramTxt} and {hw.TotalRamGb:F0} GB RAM can run the '{p.Name}' starter workflow right here locally!");
        }

        if (p.CpuFriendly && hw.TotalRamGb >= p.MinRamGb)
        {
            return new TrackReadinessReport(
                TrackId: track.Id,
                StudioId: track.StudioId,
                Status: "cpu-ready",
                BadgeText: $"Ready Locally (CPU {hw.SimdLabel})",
                Advice: $"No GPU needed to start! Your {hw.CpuCores}-core CPU ({hw.SimdLabel}) + {hw.TotalRamGb:F0} GB RAM runs the '{p.Name}' workflow smoothly right here locally.");
        }

        if (hw.HasGpu && hw.GpuVramGb > 0 && hw.GpuVramGb < p.MinVramGb)
        {
            return new TrackReadinessReport(
                TrackId: track.Id,
                StudioId: track.StudioId,
                Status: "hybrid-cloud",
                BadgeText: "Local Prep + Cloud GPU/TPU",
                Advice: $"Your {hw.GpuName} ({hw.GpuVramGb:F0} GB VRAM) is slightly under the {p.MinVramGb} GB VRAM target for heavy training — prepare datasets & captions locally, then run training on a Cloud GPU/TPU or lower batch size.");
        }

        return new TrackReadinessReport(
            TrackId: track.Id,
            StudioId: track.StudioId,
            Status: "hybrid-cloud",
            BadgeText: "Local Prep + Cloud GPU/TPU",
            Advice: $"Build, deduplicate, and caption your dataset right here on your {hw.CpuCores}-core PC ({hw.TotalRamGb:F0} GB RAM), then export a 1-click Cloud GPU/TPU training bundle (no local CUDA GPU required).");
    }

    private static string DetectSimdLabel()
    {
        if (Avx512F.IsSupported) return "AVX-512";
        if (Avx2.IsSupported) return "AVX2";
        if (Avx.IsSupported) return "AVX";
        if (AdvSimd.IsSupported) return "ARM NEON";
        return "Standard SIMD";
    }

    private static (double FreeGb, string Root) ProbeDiskSpace(string path)
    {
        try
        {
            string full = Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? Environment.CurrentDirectory : path);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                    return (Math.Round(drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1), drive.Name);
            }
        }
        catch { }
        return (0, "unknown");
    }

    private static (bool HasGpu, string Name, double VramGb, bool HasCuda) ProbeGpu()
    {
        // 1. Fast cross-platform NVIDIA check via nvidia-smi (~40ms)
        string? smi = RunQuickProcess("nvidia-smi", "--query-gpu=name,memory.total --format=csv,noheader,nounits", 1800);
        if (!string.IsNullOrWhiteSpace(smi))
        {
            string firstLine = smi.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            string[] parts = firstLine.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0]))
            {
                double vramGb = 0;
                if (parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double mib))
                    vramGb = Math.Round(mib / 1024.0, 1);
                return (true, parts[0], vramGb, true);
            }
        }

        // 2. Fast Windows display adapter registry probe (~60ms, no WMI/PowerShell overhead)
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var winGpu = ProbeWindowsRegistryGpu();
            if (winGpu.HasGpu) return winGpu;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            var linGpu = ProbeLinuxDrmGpu();
            if (linGpu.HasGpu) return linGpu;
        }

        return (false, "No dedicated GPU detected (CPU SIMD mode)", 0, false);
    }

    private static (bool HasGpu, string Name, double VramGb, bool HasCuda) ProbeWindowsRegistryGpu()
    {
        try
        {
            string? descOut = RunQuickProcess("reg.exe", @"query ""HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"" /s /v DriverDesc", 1800);
            if (string.IsNullOrWhiteSpace(descOut)) return (false, "", 0, false);

            var adapterNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string currentKey = "";
            foreach (string rawLine in descOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase))
                {
                    currentKey = line;
                    continue;
                }
                var m = Regex.Match(line, @"^DriverDesc\s+REG_SZ\s+(.+)$", RegexOptions.IgnoreCase);
                if (m.Success && !string.IsNullOrEmpty(currentKey))
                    adapterNames[currentKey] = m.Groups[1].Value.Trim();
            }

            var adapterVram = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            string? memOut = RunQuickProcess("reg.exe", @"query ""HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"" /s /v HardwareInformation.qwMemorySize", 1800);
            if (!string.IsNullOrWhiteSpace(memOut))
            {
                currentKey = "";
                foreach (string rawLine in memOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase)) { currentKey = line; continue; }
                    var m = Regex.Match(line, @"qwMemorySize\s+REG_QWORD\s+0x([0-9a-fA-F]+)", RegexOptions.IgnoreCase);
                    if (m.Success && ulong.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong bytes))
                        adapterVram[currentKey] = Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);
                }
            }

            // Pick the strongest non-virtual GPU (prefer NVIDIA > AMD > Intel)
            (string Name, double Vram, bool Cuda, int Score) best = ("", 0, false, -1);
            foreach (var (key, name) in adapterNames)
            {
                if (IgnoredDisplayAdapters.Any(bad => name.Contains(bad, StringComparison.OrdinalIgnoreCase)))
                    continue;
                double vram = adapterVram.TryGetValue(key, out var v) ? v : 0;
                bool isNvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || name.Contains("RTX", StringComparison.OrdinalIgnoreCase);
                bool isAmd = name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
                int score = (isNvidia ? 300 : isAmd ? 200 : 100) + (int)Math.Min(99, vram);
                if (score > best.Score)
                    best = (name, vram, isNvidia, score);
            }

            if (best.Score >= 0)
                return (true, best.Name, best.Vram, best.Cuda);
        }
        catch { }
        return (false, "", 0, false);
    }

    private static (bool HasGpu, string Name, double VramGb, bool HasCuda) ProbeLinuxDrmGpu()
    {
        try
        {
            if (!Directory.Exists("/sys/class/drm")) return (false, "", 0, false);
            foreach (string card in Directory.GetDirectories("/sys/class/drm", "card*"))
            {
                string vendorFile = Path.Combine(card, "device", "vendor");
                if (!File.Exists(vendorFile)) continue;
                string vendor = File.ReadAllText(vendorFile).Trim().ToLowerInvariant();
                string vramFile = Path.Combine(card, "device", "mem_info_vram_total");
                double vramGb = 0;
                if (File.Exists(vramFile) && long.TryParse(File.ReadAllText(vramFile).Trim(), out long bytes))
                    vramGb = Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);

                if (vendor == "0x10de") return (true, "NVIDIA GPU", vramGb, true);
                if (vendor == "0x1002") return (true, "AMD Radeon GPU", vramGb, false);
                if (vendor == "0x8086") return (true, "Intel GPU", vramGb, false);
            }
        }
        catch { }
        return (false, "", 0, false);
    }

    private static bool ProbeExecutableExists(string exe, string args)
    {
        return RunQuickProcess(exe, args, 1200) != null;
    }

    private static string? RunQuickProcess(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            if (!proc.Start()) return null;
            string output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            return proc.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }

    private static string BuildFriendlySummary(
        int cores, string simd, double ramGb, double freeDiskGb,
        bool hasGpu, string gpuName, double gpuVramGb, bool hasCuda)
    {
        if (hasGpu && hasCuda)
        {
            string vram = gpuVramGb > 0 ? $" ({gpuVramGb:F0} GB VRAM)" : "";
            return $"Great news! Detected {gpuName}{vram}, {cores} CPU threads ({simd}), {ramGb:F0} GB RAM, and {freeDiskGb:F0} GB free disk — you can train Voice Models, LoRAs, and Image Models right here locally.";
        }
        if (hasGpu)
        {
            string vram = gpuVramGb > 0 ? $" ({gpuVramGb:F0} GB VRAM)" : "";
            return $"Detected {gpuName}{vram}, {cores} CPU threads ({simd}), {ramGb:F0} GB RAM, and {freeDiskGb:F0} GB free disk — great for local Voice Models, Vulkan Diffusion, LLM inspection/quantization, and Cloud GPU/TPU exports.";
        }
        return $"Detected {cores} CPU threads ({simd}), {ramGb:F0} GB RAM, and {freeDiskGb:F0} GB free disk. You can build & test Voice Models and inspect/quantize LLMs locally on CPU right now, and prep datasets + emit 1-click Cloud GPU/TPU runs for big Image/LoRA jobs!";
    }
}
