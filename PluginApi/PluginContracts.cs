using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ZenithLauncher.PluginApi;

/// <summary>
/// Marks the entry-point class of a ZenithLauncher managed (.dll) plugin and supplies static discovery metadata.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ZenithPluginAttribute : Attribute
{
    public ZenithPluginAttribute(string id, string name, string version = "1.0.0")
    {
        Id = id ?? string.Empty;
        Name = name ?? string.Empty;
        Version = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version;
    }

    public ZenithPluginAttribute(string id, string name, string version, string author, string description)
        : this(id, name, version)
    {
        Author = author ?? string.Empty;
        Description = description ?? string.Empty;
    }

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string Author { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public enum PluginSettingKind
{
    Bool,
    String,
    Number,
    Select,
    Button
}

public sealed class PluginSettingSchema
{
    public string Key { get; init; } = string.Empty;
    public PluginSettingKind Kind { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public object? DefaultValue { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public string? ButtonText { get; init; }
}

public sealed class PluginProfileActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
}

public sealed class PluginInstanceInfo
{
    public string LaunchSessionId { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string LoaderType { get; init; } = "Vanilla";
    public string LoaderVersion { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public bool IsRunning { get; init; }
}

public sealed class PluginAccountInfo
{
    public string Username { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
}

public sealed class PluginAccountListEntry
{
    public string Id { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public bool IsActive { get; init; }
}

public sealed class BeforeLaunchContext
{
    public required PluginInstanceInfo Instance { get; init; }
    public List<string> ExtraJvmArgs { get; } = new();
    public Dictionary<string, string> EnvVars { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> GameArgs { get; } = new();
    public bool Cancel { get; set; }
    public string? CancelReason { get; set; }
}

public sealed class PluginLaunchOptions
{
    public string? QuickPlayServer { get; init; }
    public IReadOnlyList<string> ExtraGameArgs { get; init; } = Array.Empty<string>();
}

public sealed class PluginModInfo
{
    public string FileName { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
}

public sealed class PluginHttpRequestOptions
{
    public string Url { get; init; } = string.Empty;
    public string Method { get; init; } = "GET";
    public Dictionary<string, string>? Headers { get; init; }
    public string? Body { get; init; }
    public int TimeoutMs { get; init; } = 15000;
}

public sealed class PluginHttpResponse
{
    public bool Ok { get; init; }
    public int Status { get; init; }
    public string Body { get; init; } = string.Empty;
    public string? Error { get; init; }
}

public sealed record PluginLogEntry(string LaunchSessionId, string InstanceId, DateTimeOffset Timestamp, string Stream, string Message);

public sealed class PluginGameExitInfo
{
    public bool UserStopped { get; init; }
    public required PluginInstanceInfo Instance { get; init; }
    public int ExitCode { get; init; }
    public IReadOnlyList<string> TailLogs { get; init; } = Array.Empty<string>();
    public string? CrashReportPath { get; init; }
    public string? LatestLogPath { get; init; }
    public string? JvmErrorLogPath { get; init; }
}

public sealed class PluginInstanceSettingsInfo
{
    public string InstanceId { get; init; } = string.Empty;
    public string GameVersion { get; init; } = string.Empty;
    public string LoaderType { get; init; } = "Vanilla";
    public string LoaderVersion { get; init; } = string.Empty;
    public int EffectiveRamMb { get; init; } = 4096;
    public int? InstanceRamMb { get; init; }
    public int GlobalRamMb { get; init; } = 4096;
    public int MinRamMb { get; init; } = 512;
    public string JavaMode { get; init; } = "Recommended";
    public string CustomJavaPath { get; init; } = string.Empty;
    public string EffectiveJvmArgs { get; init; } = string.Empty;
    public string? InstanceJvmArgs { get; init; }
    public int SystemMemoryMb { get; init; } = 8192;
}

public sealed class PluginInstanceSettingsUpdate
{
    public string? GameVersion { get; init; }
    public string? LoaderType { get; init; }
    public string? LoaderVersion { get; init; }
    public string? JavaMode { get; init; }
    public string? CustomJavaPath { get; init; }
    public int? MinRamMb { get; init; }
    public int? RamMb { get; init; }
    public string? JvmArgs { get; init; }
    public bool ResetJavaToRecommended { get; init; }
    public bool ClearInstanceJvmArgs { get; init; }
    public IReadOnlyList<string>? RemoveJvmArgTokens { get; init; }
}

public enum HomeWidgetPlacement
{
    Top,
    Bottom
}

public enum InstanceActionPlacement
{
    OverviewToolbar,
    ModsToolbar
}

public sealed class PluginSidebarPageDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? IconSvgData { get; init; }
    public int Order { get; init; } = 100;
    public Func<Control?> Factory { get; init; } = static () => null;
}

public sealed class PluginHomeWidgetDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public HomeWidgetPlacement Placement { get; init; } = HomeWidgetPlacement.Top;
    public int Order { get; init; } = 100;
    public Func<Control?> Factory { get; init; } = static () => null;
}

public sealed class PluginInstanceTabDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? IconSvgData { get; init; }
    public int Order { get; init; } = 100;
    public Func<PluginInstanceInfo, Control?> Factory { get; init; } = static _ => null;
}

public sealed class PluginInstanceActionDescriptor
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public InstanceActionPlacement Placement { get; init; } = InstanceActionPlacement.OverviewToolbar;
    public int Order { get; init; } = 100;
    public Func<PluginInstanceInfo, bool>? IsVisible { get; init; }
    public Func<PluginInstanceInfo, Task> ExecuteAsync { get; init; } = static _ => Task.CompletedTask;
}

public sealed class PluginOverlayDescriptor
{
    public string Id { get; init; } = string.Empty;
    public int ZIndex { get; init; } = 0;
    public bool IsHitTestVisible { get; init; } = false;
    /// <summary>When true, mounts strictly inside the Row 1 workspace layer below the top header, console drawer, and modals.</summary>
    public bool WorkspaceOnly { get; init; }
    public Func<Control?> Factory { get; init; } = static () => null;
}

public sealed class PluginServerPingResult
{
    public bool Success { get; init; }
    public string Motd { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public int OnlinePlayers { get; init; }
    public int MaxPlayers { get; init; }
    public long LatencyMs { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Runtime-agnostic host API exposed to both JS plugins (Stage 1) and managed .NET plugins (Stage 2).
/// </summary>
public interface IPluginHost
{
    IServiceProvider Services => EmptyPluginServiceProvider.Instance;
    CancellationToken LifetimeToken => CancellationToken.None;

    string LauncherVersion { get; }
    string PluginsDirectory { get; }
    string CurrentLanguage { get; }

    IReadOnlyList<PluginInstanceInfo> GetInstances();
    PluginInstanceInfo? GetSelectedInstance();
    PluginInstanceInfo? GetInstanceById(string instanceId);

    /// <summary>
    /// Returns only public metadata of the active account (username and account type; never tokens or secrets).
    /// </summary>
    PluginAccountInfo? GetActiveAccount();

    IReadOnlyList<PluginAccountListEntry> ListAccounts();
    PluginAccountListEntry AddOfflineAccount(string username);
    bool SetActiveAccount(string idOrUsername);
    bool RemoveOfflineAccount(string idOrUsername);

    void ShowToast(string message);
    void ShowToast(string message, string? tone) => ShowToast(message);
    void ShowDialog(string title, string message);
    void CopyTextToClipboard(string text);

    void LogInfo(string pluginId, string message);
    void LogWarn(string pluginId, string message);
    void LogError(string pluginId, string message);

    string HttpGetText(string url);
    string HttpPostJson(string url, string jsonBody);
    Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default);
    Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default);

    string GetPluginDataDir(string pluginId);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadFileText(string path);
    void WriteFileText(string path, string content);
    void CreateDirectory(string path);
    void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true);
    void ZipDirectory(string sourceDir, string zipFilePath);
    void DeleteFile(string path);
    void DeleteDirectory(string path, bool recursive = true);
    void MovePath(string sourcePath, string destPath, bool overwrite = true);
    void UnzipArchive(string zipPath, string destDir, bool overwrite = true);
    IReadOnlyList<string> ListDirectory(string path);

    Dictionary<string, JsonElement> LoadPluginConfig(string pluginId);
    void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values);
    void NotifyConfigUpdated(string pluginId, string key, JsonElement value);

    Window? GetMainWindow();
    void OpenInstanceFolder(string instanceId, string? subfolder = null);
    bool OpenInstanceFile(string instanceId, string relativePath) => false;
    IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId);
    PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId);
    Task<bool> UpdateInstanceSettingsAsync(string instanceId, PluginInstanceSettingsUpdate update);
    Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled);
    void OpenInstanceSettings(string instanceId, string? tab = null);
    Task<bool> LaunchInstanceAsync(string instanceId, PluginLaunchOptions? options = null);
    bool KillInstance(string instanceId);
    Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000);
    void SetDiscordOverride(string? details, string? state);
    void ClearDiscordOverride();

    void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor);
    void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor);
    void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor);
    void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor);
    void RegisterOverlayControl(PluginOverlayDescriptor descriptor);
    void UpdateSlotTitle(string slotId, string title);
    void UnregisterUiSlot(string slotId);
}

/// <summary>
/// Optional interface for managed plugins that supply a custom Avalonia UI settings panel.
/// </summary>
public interface ICustomSettingsViewPlugin
{
    Control? CreateSettingsView();
}

/// <summary>
/// Primary entry-point contract implemented by managed .NET (.dll) plugins for ZenithLauncher.
/// </summary>
public interface IZenithPlugin : IDisposable
{
    IReadOnlyList<PluginSettingSchema> SettingsSchema => Array.Empty<PluginSettingSchema>();
    IReadOnlyList<PluginProfileActionDescriptor> ProfileActions => Array.Empty<PluginProfileActionDescriptor>();

    void Initialize(IPluginHost host);

    Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default) => Task.CompletedTask;
    Task OnGameLaunchedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
    Task OnGameExitedAsync(PluginInstanceInfo instance, int exitCode) => Task.CompletedTask;
    Task OnGameExitedAsync(PluginGameExitInfo exitInfo) => OnGameExitedAsync(exitInfo.Instance, exitInfo.ExitCode);
    void OnLogReceived(string line) { }
    void OnGameLog(PluginLogEntry entry) => OnLogReceived(entry.Message);
    Task OnInstanceCreatedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
    Task OnInstanceDeletedAsync(string instanceId) => Task.CompletedTask;
    Task OnInstanceSelectedAsync(PluginInstanceInfo? instance) => Task.CompletedTask;
    Task OnThemeChangedAsync(string accentHex) => Task.CompletedTask;
    Task OnLanguageChangedAsync(string languageCode) => Task.CompletedTask;
    void OnSettingChanged(string key, object? value) { }
    Task OnSettingButtonAsync(string key) => Task.CompletedTask;
    Task OnProfileActionAsync(string actionId, PluginInstanceInfo instance) => Task.CompletedTask;
}
