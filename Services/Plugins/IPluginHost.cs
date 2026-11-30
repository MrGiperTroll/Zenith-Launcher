using System.Collections.Generic;
using System.Text.Json;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Runtime-agnostic host API exposed to both JS plugins (Stage 1) and managed .NET plugins (Stage 2).
/// Sensitive operations enforce capability permissions inside the C# host implementation.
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
