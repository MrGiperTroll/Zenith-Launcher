using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.PluginApi;

public sealed class PluginCatalogIdentifyResult
{
    public bool Found { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string Sha1 { get; init; } = string.Empty;
    public string Sha512 { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string ProjectId { get; init; } = string.Empty;
    public string Slug { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string VersionId { get; init; } = string.Empty;
    public string VersionNumber { get; init; } = string.Empty;
    public string? ModId { get; init; }
}

public sealed class PluginCatalogFindRequest
{
    public string? ProjectId { get; init; }
    public string? ModId { get; init; }
    public string? Query { get; init; }
    public string? Source { get; init; }
    public string? GameVersion { get; init; }
    public string? Loader { get; init; }
    public string? FileNameHint { get; init; }
    public string? RequesterFilePath { get; init; }
    public string? VersionRange { get; init; }
}

public sealed class PluginCatalogVersionInfo
{
    public string Source { get; init; } = string.Empty;
    public string ProjectId { get; init; } = string.Empty;
    public string ProjectTitle { get; init; } = string.Empty;
    public string VersionId { get; init; } = string.Empty;
    public string VersionNumber { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public string? Sha512 { get; init; }
    public string? Sha1 { get; init; }
    public IReadOnlyList<string> GameVersions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Loaders { get; init; } = Array.Empty<string>();
}

public sealed class PluginCatalogInstallRequest
{
    public string InstanceId { get; init; } = string.Empty;
    public PluginCatalogVersionInfo? Version { get; init; }
    public string? Source { get; init; }
    public string? ProjectId { get; init; }
    public string? VersionId { get; init; }
    public string? FileName { get; init; }
    public string? DownloadUrl { get; init; }
    public string? ExpectedSha512 { get; init; }
    public string? ExpectedSha1 { get; init; }
    public string? ReplaceFileName { get; init; }
    public string? ModId { get; init; }
    public string? VersionRange { get; init; }
}

public sealed class PluginCatalogInstallResult
{
    public bool Success { get; init; }
    public string InstanceId { get; init; } = string.Empty;
    public string InstalledFileName { get; init; } = string.Empty;
    public string InstalledPath { get; init; } = string.Empty;
    public string? BackupFilePath { get; init; }
    public string? Error { get; init; }
}

public interface IPluginCatalogService
{
    Task<PluginCatalogIdentifyResult> IdentifyModAsync(string filePath, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, PluginCatalogIdentifyResult>> IdentifyModsAsync(
        IReadOnlyList<string> filePaths,
        CancellationToken ct = default);
    Task<PluginCatalogVersionInfo?> FindCompatibleVersionAsync(
        PluginCatalogFindRequest request,
        CancellationToken ct = default);
    Task<PluginCatalogInstallResult> InstallModAsync(
        PluginCatalogInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
    Task<PluginCatalogInstallResult> FindAndInstallCompatibleModAsync(
        string instanceId,
        PluginCatalogFindRequest request,
        string? replaceFileName = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default) =>
        Task.FromResult(new PluginCatalogInstallResult
        {
            Success = false,
            InstanceId = instanceId,
            Error = "Not supported by host."
        });
}

public sealed class PluginJavaInstallation
{
    public string Path { get; init; } = string.Empty;
    public int MajorVersion { get; init; }
    public string VersionText { get; init; } = string.Empty;
    public string Architecture { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public bool IsValid { get; init; }
    public bool IsVulnerable { get; init; }
}

public sealed class PluginJavaDownloadResult
{
    public bool Success { get; init; }
    public int MajorVersion { get; init; }
    public string? JavaPath { get; init; }
    public string? Error { get; init; }
}

public interface IPluginJavaService
{
    int GetRecommendedMajor(string? gameVersion);
    Task<IReadOnlyList<PluginJavaInstallation>> ListInstalledAsync(CancellationToken ct = default);
    Task<PluginJavaDownloadResult> DownloadAdoptiumAsync(
        int majorVersion,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
}

public sealed class PluginModCompatibilityIssue
{
    public string FileName { get; init; } = string.Empty;
    public string? ConflictingFileName { get; init; }
    public string ModId { get; init; } = string.Empty;
    public string ModName { get; init; } = string.Empty;
    public string InstalledVersion { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public IReadOnlyList<string> DetectedLoaders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExpectedMinecraftRanges { get; init; } = Array.Empty<string>();
    public string? RequiredModId { get; init; }
    public string? RequiredVersionRange { get; init; }
}

public sealed class PluginModCompatibilityReport
{
    public string InstanceId { get; init; } = string.Empty;
    public string InstanceGameVersion { get; init; } = string.Empty;
    public string InstanceLoader { get; init; } = string.Empty;
    public int TotalEnabledMods { get; init; }
    public int CompatibleModsCount { get; init; }
    public int IncompatibleModsCount { get; init; }
    public int UnknownModsCount { get; init; }
    public string? DominantLoader { get; init; }
    public double DominantLoaderShare { get; init; }
    public string? DominantMinecraftVersion { get; init; }
    public double DominantVersionShare { get; init; }
    public bool IsWholeModpackMismatch { get; init; }
    public IReadOnlyList<PluginModCompatibilityIssue> Issues { get; init; } = Array.Empty<PluginModCompatibilityIssue>();
}

public interface IPluginModAuditService
{
    PluginModCompatibilityReport? AnalyzeInstance(string instanceId);
}
