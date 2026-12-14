// Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

using System.Text.Json.Serialization;

namespace AshForge.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ForgeLaunchMode
{
    Desktop,
    Web,
    Both
}

public sealed record ForgeAppDefinition(
    string Id,
    string Name,
    string Tagline,
    string Description,
    string Category,
    string Icon,
    string AccentHex,
    string GitHubRepo,
    string License,
    string DesktopExeWindows,
    string WebExeWindows,
    string WebExeLinux,
    string WebServeArgsTemplate,
    int DefaultWebPort,
    string HealthPath,
    bool SupportsDesktop,
    bool SupportsWeb,
    string[] WindowsAssetPatterns,
    string[] LinuxAssetPatterns,
    string WebsiteUrl,
    string[] Tags,
    string Status = "available",
    string? LatestVersionHint = null);

public sealed record OrchestratorReleaseSpec(
    string Repo,
    string LatestVersion,
    string? MinRecommendedVersion = null,
    string? ReleaseUrl = null,
    string? WindowsSetupPattern = null,
    string? WindowsZipPattern = null,
    string? LinuxZipPattern = null,
    string? Notes = null);

public sealed record CatalogAnnouncement(
    string Id,
    string Level,
    string Title,
    string Message);

public sealed record ForgeCatalogManifest(
    string SchemaVersion,
    DateTimeOffset UpdatedAtUtc,
    string CatalogUrl,
    OrchestratorReleaseSpec? Orchestrator,
    IReadOnlyList<CatalogAnnouncement> Announcements,
    IReadOnlyList<ForgeAppDefinition> Apps,
    string Source = "built-in");

public sealed record OrchestratorSelfUpdateStatus(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string? ReleaseUrl,
    string? SetupDownloadUrl,
    string? Notes,
    string ManifestSource,
    DateTimeOffset? ManifestUpdatedAtUtc);

public sealed record GitHubReleaseAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes);

public sealed record GitHubReleaseInfo(
    string Repo,
    string TagName,
    string Title,
    string HtmlUrl,
    DateTimeOffset PublishedAt,
    string Body,
    IReadOnlyList<GitHubReleaseAsset> Assets,
    bool FromCache = false);

public sealed class InstalledAppRecord
{
    public string AppId { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public bool IsLinkedLocal { get; set; }
    public string? DesktopExecutablePath { get; set; }
    public string? WebExecutablePath { get; set; }
    public string? AssetName { get; set; }
    public string? AssetSha256 { get; set; }
    public bool Sha256Verified { get; set; }
    public ForgeLaunchMode PreferredMode { get; set; } = ForgeLaunchMode.Desktop;
    public int CustomWebPort { get; set; }
    public string WebBindHost { get; set; } = "127.0.0.1";
    public DateTimeOffset InstalledAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AshForgeStateFile
{
    public string SchemaVersion { get; set; } = "1.0";
    public string DefaultWorkspaceDir { get; set; } = "";
    public string DefaultBindHost { get; set; } = "127.0.0.1";
    public string? CustomCatalogUrl { get; set; }
    public string? HavenModelsDir { get; set; }
    public string? HavenServerUrl { get; set; }
    public List<string> ExtraWeightScanDirs { get; set; } = [];
    public Dictionary<string, InstalledAppRecord> InstalledApps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> CompletedGuideSteps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record GuideDataRecipe(
    string Headline,
    string Formats,
    string SweetSpot,
    string Avoid);

public sealed record GuideStarterPreset(
    string Name,
    string Summary,
    int MinRamGb,
    int MinVramGb,
    int MinDiskGb,
    bool CpuFriendly);

public sealed record GuideStep(
    int StepNumber,
    string Id,
    string Title,
    string Summary,
    string ProTip);

public sealed record GuideMistake(
    string Trap,
    string WhyItHurts,
    string HowForgePreventsIt);

public sealed record BuilderTrack(
    string Id,
    string StudioId,
    string GoalLabel,
    string ShortTitle,
    string Icon,
    string AccentHex,
    string Difficulty,
    string EstimatedTime,
    string OutputArtifact,
    string WhatYouBuild,
    GuideDataRecipe DataRecipe,
    GuideStarterPreset StarterPreset,
    IReadOnlyList<GuideStep> Steps,
    IReadOnlyList<GuideMistake> CommonMistakes,
    string WhereToRun);

public sealed record GlossaryItem(
    string Term,
    string PlainEnglish);

public sealed record BuilderGuideManifest(
    string SchemaVersion,
    DateTimeOffset UpdatedAtUtc,
    string GuidesUrl,
    string Headline,
    string Intro,
    IReadOnlyList<BuilderTrack> Tracks,
    IReadOnlyList<GlossaryItem> Glossary,
    string Source = "built-in");

public sealed record HardwareProfile(
    string OsName,
    string Architecture,
    int CpuCores,
    string SimdLabel,
    double TotalRamGb,
    double FreeDiskGb,
    string DiskRoot,
    bool HasGpu,
    string GpuName,
    double GpuVramGb,
    bool HasCuda,
    bool HasFfmpeg,
    string FriendlySummary);

public sealed record TrackReadinessReport(
    string TrackId,
    string StudioId,
    string Status,
    string BadgeText,
    string Advice);

public sealed record ForgedWeightArtifact(
    string FilePath,
    string FileName,
    string Format,
    string Modality,
    string SourceStudio,
    long SizeBytes,
    int TensorCount,
    string ArchitectureHint,
    string HeaderSummary,
    string FastFingerprint,
    bool HeaderValid,
    bool DeployedInHaven,
    string? HavenTargetPath,
    DateTimeOffset LastModifiedUtc);

public sealed record HavenConnectionStatus(
    bool ServerOnline,
    string ServerUrl,
    string ModelsRootDir,
    bool ModelsDirExists,
    string StatusSummary,
    IReadOnlyDictionary<string, int> DeployedCountsByModality);

public sealed record WeightDeployResult(
    bool Success,
    string SourcePath,
    string TargetPath,
    string Modality,
    string Sha256,
    long SizeBytes,
    string Message);

public sealed record AppRuntimeStatus(
    string AppId,
    bool DesktopRunning,
    int? DesktopPid,
    bool WebRunning,
    int? WebPid,
    string? WebUrl,
    bool WebHealthy,
    string? LastError,
    DateTimeOffset? StartedAtUtc);

public sealed record ForgeAppStatusView(
    ForgeAppDefinition App,
    bool IsInstalled,
    InstalledAppRecord? Installed,
    GitHubReleaseInfo? LatestRelease,
    bool UpdateAvailable,
    string? LatestVersion,
    string? RecommendedAssetName,
    long RecommendedAssetBytes,
    AppRuntimeStatus Runtime,
    string EffectiveWebUrl);

public sealed record InstallProgressEvent(
    string AppId,
    string Stage,
    double Percent,
    string Message);

public sealed record InstallResult(
    bool Success,
    string AppId,
    string Version,
    string InstallDir,
    bool Sha256Verified,
    string? Sha256,
    string Message,
    InstalledAppRecord? Record = null);

public sealed record OrchestratorOperationJob(
    string JobId,
    string AppId,
    string Kind,
    string Status,
    double ProgressPercent,
    string Stage,
    string Message,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    IReadOnlyList<string> Logs);
