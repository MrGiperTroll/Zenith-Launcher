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
    public bool Cancel { get; set; }
    public string? CancelReason { get; set; }
}

/// <summary>
/// Runtime-agnostic host API exposed to both JS plugins (Stage 1) and managed .NET plugins (Stage 2).
/// </summary>
public interface IPluginHost
{
    string LauncherVersion { get; }
    string PluginsDirectory { get; }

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
    void ShowDialog(string title, string message);
    void CopyTextToClipboard(string text);

    void LogInfo(string pluginId, string message);
    void LogWarn(string pluginId, string message);
    void LogError(string pluginId, string message);

    string HttpGetText(string url);
    string HttpPostJson(string url, string jsonBody);

    string GetPluginDataDir(string pluginId);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadFileText(string path);
    void WriteFileText(string path, string content);
    void CreateDirectory(string path);
    void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true);
    void ZipDirectory(string sourceDir, string zipFilePath);
    IReadOnlyList<string> ListDirectory(string path);

    Dictionary<string, JsonElement> LoadPluginConfig(string pluginId);
    void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values);
    void NotifyConfigUpdated(string pluginId, string key, JsonElement value);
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
    void OnLogReceived(string line) { }
    Task OnInstanceCreatedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
    Task OnInstanceDeletedAsync(string instanceId) => Task.CompletedTask;
    void OnSettingChanged(string key, object? value) { }
    Task OnSettingButtonAsync(string key) => Task.CompletedTask;
    Task OnProfileActionAsync(string actionId, PluginInstanceInfo instance) => Task.CompletedTask;
}
