// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Runtime.InteropServices;

namespace AshForge.Core;

/// <summary>
/// Built-in verified catalog of Ash Forge Model Creation Studios.
/// All *-forge studios produce portable .safetensors and GGUF v3 weights for local deployment.
/// </summary>
public static class ForgeCatalog
{
    public const string OrchestratorVersion = "1.2.0";
    public const string OrchestratorRepo = "ash-forge/ash-forge";

    public static IReadOnlyList<ForgeAppDefinition> DefaultApps { get; } =
    [
        new ForgeAppDefinition(
            Id: "vocal-forge",
            Name: "Vocal Forge",
            Tagline: "From-Scratch Voice Model Creation Studio",
            Description: "Zero-NuGet .NET 10 voice model creation studio. Record or import multi-format audio (.wav/.m4a/.mp3/.flac), profile musical vocal range, curate 24 kHz shards, train Flow-Matching Acoustic DiT + HavenNeuralVocoder on CPU SIMD or CUDA/Cloud TPU, and package portable HavenVoiceBundle .safetensors & GGUF v3 (Q8_0/BF16/F16/F32).",
            Category: "Voice & Audio Foundry",
            Icon: "🎙️",
            AccentHex: "#38BDF8",
            GitHubRepo: "ash-forge/vocal-forge",
            License: "AGPLv3 / Commercial",
            DesktopExeWindows: "VocalForge.exe",
            WebExeWindows: "vocal-forge.exe",
            WebExeLinux: "vocal-forge",
            WebServeArgsTemplate: "serve --host {host} --port {port} --workspace \"{workspace}\"",
            DefaultWebPort: 18940,
            HealthPath: "/api/health",
            SupportsDesktop: true,
            SupportsWeb: true,
            WindowsAssetPatterns: ["VocalForge-*-win-x64.zip", "*win-x64*.zip"],
            LinuxAssetPatterns: ["VocalForge-*-linux-x64.zip", "*linux-x64*.zip"],
            WebsiteUrl: "https://ash-forge.com/#studios",
            Tags: ["Voice Models", "GGUF v3 Q8_0", "WPF + Web UI", "Zero-NuGet .NET 10"]),

        new ForgeAppDefinition(
            Id: "diffusion-forge",
            Name: "Diffusion Forge",
            Tagline: "From-Scratch Image Diffusion Creation Studio",
            Description: "Clean-room zero-NuGet .NET 10 image model creation studio. Train 4-ch or 16-ch FLUX-grade KL-VAEs, Text Transformers, and Rectified Flow DiTs strictly from your own datasets with CUDA/cuBLAS, Vulkan SPIR-V, AVX2, .dflat FP16 caching, WD14 ONNX captioning, and HavenBundle + GGUF v3 export.",
            Category: "Image Foundry",
            Icon: "🔥",
            AccentHex: "#F59E0B",
            GitHubRepo: "ash-forge/diffusion-forge",
            License: "AGPLv3 / Commercial",
            DesktopExeWindows: "DiffusionForge.exe",
            WebExeWindows: "diffusion-forge.exe",
            WebExeLinux: "diffusion-forge",
            WebServeArgsTemplate: "serve \"{workspace}\" --host {host} --port {port}",
            DefaultWebPort: 18810,
            HealthPath: "/health",
            SupportsDesktop: true,
            SupportsWeb: true,
            WindowsAssetPatterns: ["DiffusionForge-*-win-x64.zip", "*win-x64*.zip"],
            LinuxAssetPatterns: ["DiffusionForge-*-linux-x64.zip", "*linux-x64*.tar.gz", "*linux-x64*.zip"],
            WebsiteUrl: "https://ash-forge.com/#studios",
            Tags: ["From-Scratch DiT", "CUDA / Vulkan", "GGUF v3", "Zero-NuGet .NET 10"]),

        new ForgeAppDefinition(
            Id: "lora-forge",
            Name: "LoRA Forge",
            Tagline: "Universal Image & Video LoRA Studio",
            Description: "Zero-bloat .NET 10 dataset preparation, perceptual deduplication, WD14 ONNX & Vision LLM captioning, and universal image & video LoRA training (SD 1.5, SDXL, Pony, FLUX.1, Wan 2.1/2.2, LTX-2) across CPU, CUDA, and Cloud TPU — with desktop WPF and headless Web UI.",
            Category: "LoRA & Adapter Foundry",
            Icon: "🧪",
            AccentHex: "#A78BFA",
            GitHubRepo: "ash-forge/lora-forge",
            License: "AGPLv3 / Commercial",
            DesktopExeWindows: "LoraForge.exe",
            WebExeWindows: "lora-forge.exe",
            WebExeLinux: "lora-forge",
            WebServeArgsTemplate: "serve --host {host} --port {port}",
            DefaultWebPort: 7865,
            HealthPath: "/api/health",
            SupportsDesktop: true,
            SupportsWeb: true,
            WindowsAssetPatterns: ["LoraForge-*-win-x64.zip", "*win-x64*.zip"],
            LinuxAssetPatterns: ["LoraForge-*-linux-x64.tar.gz", "*linux-x64*.tar.gz", "*linux-x64*.zip"],
            WebsiteUrl: "https://ash-forge.com/#studios",
            Tags: ["Kohya .safetensors", "Image + Video", "WPF + Web UI", "CUDA / TPU"]),

        new ForgeAppDefinition(
            Id: "mind-forge",
            Name: "Mind Forge",
            Tagline: "LLM & Universal Weights Foundry",
            Description: "Flagship Ash Forge LLM creation studio & 400 GB zero-copy weights foundry (formerly ModelStudio IDE). Opens 400+ GB GGUF, SafeTensors, and ONNX checkpoints in <309ms via zero-copy MemoryMappedFile with from-scratch LLM creation, precision quantization, SLERP model merging, Jinja2 template editing, and direct Haven/Ollama/HF export.",
            Category: "LLM Foundry",
            Icon: "🧠",
            AccentHex: "#34D399",
            GitHubRepo: "ash-forge/mind-forge",
            License: "MIT",
            DesktopExeWindows: "MindForge.exe",
            WebExeWindows: "mind-forge.exe",
            WebExeLinux: "mind-forge",
            WebServeArgsTemplate: "",
            DefaultWebPort: 18920,
            HealthPath: "/api/health",
            SupportsDesktop: true,
            SupportsWeb: false,
            WindowsAssetPatterns: ["MindForge-*-win-x64*.zip", "ModelStudio-IDE-*-win-x64-Portable.zip", "*win-x64*Portable*.zip", "*win-x64*.zip"],
            LinuxAssetPatterns: ["MindForge-*-linux-x64*.zip", "*linux-x64*.tar.gz", "*linux-x64*.zip"],
            WebsiteUrl: "https://ash-forge.com/#studios",
            Tags: ["LLM Foundry", "400GB Zero-Copy", "SLERP & Quant", "GGUF / ONNX", "MIT"])
    ];

    public static string NormalizeStudioId(string? appId)
    {
        string id = (appId ?? "").Trim();
        return id.Equals("model-studio-ide", StringComparison.OrdinalIgnoreCase) ? "mind-forge" : id;
    }

    public static ForgeAppDefinition? FindById(string appId)
    {
        string normalized = NormalizeStudioId(appId);
        return DefaultApps.FirstOrDefault(a => a.Id.Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static GitHubReleaseAsset? PickPlatformAsset(ForgeAppDefinition app, GitHubReleaseInfo? release)
    {
        if (release == null || release.Assets.Count == 0) return null;
        string[] patterns = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? app.WindowsAssetPatterns
            : app.LinuxAssetPatterns;

        foreach (string pat in patterns)
        {
            foreach (var asset in release.Assets)
            {
                if (MatchesGlob(asset.Name, pat))
                    return asset;
            }
        }
        return null;
    }

    public static bool MatchesGlob(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        string regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(text, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public static bool IsNewerVersion(string? installedVersion, string? latestTag)
    {
        if (string.IsNullOrWhiteSpace(latestTag)) return false;
        if (string.IsNullOrWhiteSpace(installedVersion)) return true;

        string a = NormalizeVersion(installedVersion);
        string b = NormalizeVersion(latestTag);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;

        if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb))
            return vb > va;

        return !a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeVersion(string raw)
    {
        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        int dash = s.IndexOf('-');
        if (dash > 0) s = s[..dash];
        return s.Trim();
    }
}
