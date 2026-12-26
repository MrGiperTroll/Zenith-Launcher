using System.Collections.Generic;
using System.Text.Json.Serialization;
using ZenithLauncher.Services;

namespace ZenithLauncher.Models.Catalog;

public sealed record ContentUpdateCandidate(
    string CurrentFilePath,
    bool IsDisabled,
    string ProjectId,
    string VersionId,
    string CurrentVersionName,
    string LatestVersionNumber,
    string DownloadUrl,
    string NewFileName,
    string? ExpectedSha512,
    string Source,
    string? ExpectedSha1 = null,
    IReadOnlyList<ModrinthDependency>? RequiredDependencies = null);

public sealed record ContentUpdateProgress(
    int Completed,
    int Total,
    string CurrentItemName,
    string Status);

public sealed record ContentUpdateApplyResult(
    bool Success,
    string? NewFilePath,
    string? BackupFilePath,
    string? Error,
    IReadOnlyList<string>? InstalledDependencies = null,
    IReadOnlyList<string>? MissingDependencies = null);

public sealed class ModrinthVersionFilesUpdateRequest
{
    [JsonPropertyName("hashes")]
    public List<string> Hashes { get; set; } = new();

    [JsonPropertyName("algorithm")]
    public string Algorithm { get; set; } = "sha512";

    [JsonPropertyName("loaders")]
    public List<string> Loaders { get; set; } = new();

    [JsonPropertyName("game_versions")]
    public List<string> GameVersions { get; set; } = new();
}

public sealed class ModrinthVersionUpdateDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<ModrinthVersionFileDto> Files { get; set; } = new();

    [JsonPropertyName("dependencies")]
    public List<ModrinthDependencyDto>? Dependencies { get; set; }
}

public sealed class ModrinthDependencyDto
{
    [JsonPropertyName("version_id")]
    public string? VersionId { get; set; }

    [JsonPropertyName("project_id")]
    public string? ProjectId { get; set; }

    [JsonPropertyName("dependency_type")]
    public string? DependencyType { get; set; }
}

public sealed class ModrinthVersionFileDto
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("filename")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("primary")]
    public bool Primary { get; set; }

    [JsonPropertyName("hashes")]
    public Dictionary<string, string>? Hashes { get; set; }
}
