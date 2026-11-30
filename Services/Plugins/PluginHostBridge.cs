using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Shared host implementation backing plugin capabilities, account operations, HTTP limits, and protected paths.
/// </summary>
public sealed class PluginHostBridge : IPluginHost
{
    public const int MaxNetworkResponseBytes = 2 * 1024 * 1024; // 2 MB

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private readonly IInstanceService _instanceService;
    private readonly IAccountService _accountService;
    private readonly Action<string>? _showToast;
    private readonly Action<string, string>? _showDialog;
    private readonly Action<string>? _copyToClipboard;
    private readonly Action<string, string, JsonElement>? _onConfigUpdated;
    private readonly Action? _onAccountsChanged;
    private readonly Func<string>? _getLauncherVersion;
    private readonly Func<Window?>? _getMainWindow;
    private PluginUiSlotRegistry? _slotRegistry;

    public PluginHostBridge(
        IInstanceService instanceService,
        IAccountService accountService,
        Action<string>? showToast = null,
        Action<string, string>? showDialog = null,
        Action<string>? copyToClipboard = null,
        Action<string, string, JsonElement>? onConfigUpdated = null,
        Action? onAccountsChanged = null,
        Func<string>? getLauncherVersion = null,
        Func<Window?>? getMainWindow = null)
    {
        _instanceService = instanceService ?? throw new ArgumentNullException(nameof(instanceService));
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _showToast = showToast;
        _showDialog = showDialog;
        _copyToClipboard = copyToClipboard;
        _onConfigUpdated = onConfigUpdated;
        _onAccountsChanged = onAccountsChanged;
        _getLauncherVersion = getLauncherVersion;
        _getMainWindow = getMainWindow;
    }

    internal void AttachSlotRegistry(PluginUiSlotRegistry registry) => _slotRegistry = registry;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZenithLauncher-PluginHost/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public string LauncherVersion => _getLauncherVersion?.Invoke() ??
        (typeof(PluginHostBridge).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public string PluginsDirectory => ZenithPaths.PluginsDir;

    public IReadOnlyList<PluginInstanceInfo> GetInstances() =>
        _instanceService.GetInstances().Select(PluginInstanceMapper.FromModel).ToList();

    public PluginInstanceInfo? GetSelectedInstance()
    {
        var selected = _instanceService.GetSelectedInstance();
        return selected == null ? null : PluginInstanceMapper.FromModel(selected);
    }

    public PluginInstanceInfo? GetInstanceById(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return null;

        var match = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        return match == null ? null : PluginInstanceMapper.FromModel(match);
    }

    public PluginAccountInfo? GetActiveAccount()
    {
        var active = _accountService.GetActiveAccount();
        if (active == null)
            return null;

        return new PluginAccountInfo
        {
            Username = active.Username ?? string.Empty,
            AccountType = active.Type.ToString()
        };
    }

    public IReadOnlyList<PluginAccountListEntry> ListAccounts() =>
        ListAccountsInternal();

    public PluginAccountListEntry AddOfflineAccount(string username) =>
        AddOfflineAccountInternal(username);

    public bool SetActiveAccount(string idOrUsername) =>
        SetActiveAccountInternal(idOrUsername);

    public bool RemoveOfflineAccount(string idOrUsername) =>
        RemoveOfflineAccountInternal(idOrUsername);

    internal IReadOnlyList<PluginAccountListEntry> ListAccountsInternal()
    {
        var activeId = _accountService.GetActiveAccount()?.Id;
        return _accountService.GetAccounts()
            .Select(a => new PluginAccountListEntry
            {
                Id = a.Id,
                Username = a.Username,
                AccountType = a.Type.ToString(),
                IsActive = !string.IsNullOrEmpty(activeId) && string.Equals(a.Id, activeId, StringComparison.OrdinalIgnoreCase)
            })
            .ToList();
    }

    internal PluginAccountListEntry AddOfflineAccountInternal(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("Offline username cannot be empty.", nameof(username));

        var trimmed = username.Trim();
        var acc = _accountService.AddOfflineAccount(trimmed);
        PluginUiDispatch.Run(() => _onAccountsChanged?.Invoke());
        return new PluginAccountListEntry
        {
            Id = acc.Id,
            Username = acc.Username,
            AccountType = acc.Type.ToString(),
            IsActive = true
        };
    }

    internal bool SetActiveAccountInternal(string idOrUsername)
    {
        if (string.IsNullOrWhiteSpace(idOrUsername))
            return false;

        var target = FindAccountByIdOrUsername(idOrUsername.Trim());
        if (target == null)
            return false;

        _accountService.SetActiveAccount(target.Id);
        PluginUiDispatch.Run(() => _onAccountsChanged?.Invoke());
        return true;
    }

    internal bool RemoveOfflineAccountInternal(string idOrUsername)
    {
        if (string.IsNullOrWhiteSpace(idOrUsername))
            return false;

        var target = FindAccountByIdOrUsername(idOrUsername.Trim());
        if (target == null)
            return false;

        if (target.Type != AccountType.Offline)
            throw new UnauthorizedAccessException("Only Offline accounts can be removed by plugins.");

        _accountService.RemoveAccount(target.Id);
        PluginUiDispatch.Run(() => _onAccountsChanged?.Invoke());
        return true;
    }

    private AccountModel? FindAccountByIdOrUsername(string query)
    {
        var all = _accountService.GetAccounts();
        return all.FirstOrDefault(a => string.Equals(a.Id, query, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(a => a.Type == AccountType.Offline && string.Equals(a.Username, query, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(a => string.Equals(a.Username, query, StringComparison.OrdinalIgnoreCase));
    }

    public void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        PluginUiDispatch.Run(() => _showToast?.Invoke(message));
    }

    public void ShowDialog(string title, string message)
    {
        var safeTitle = string.IsNullOrWhiteSpace(title) ? "Plugin" : title;
        var safeMsg = message ?? string.Empty;
        PluginUiDispatch.Run(() => _showDialog?.Invoke(safeTitle, safeMsg));
    }

    public void CopyTextToClipboard(string text)
    {
        var payload = text ?? string.Empty;
        PluginUiDispatch.Run(() => _copyToClipboard?.Invoke(payload));
    }

    public void LogInfo(string pluginId, string message) =>
        LauncherLog.Info($"[Plugin:{pluginId}] {message}");

    public void LogWarn(string pluginId, string message) =>
        LauncherLog.Warn($"[Plugin:{pluginId}] {message}");

    public void LogError(string pluginId, string message) =>
        LauncherLog.Error($"[Plugin:{pluginId}] {message}");

    public string HttpGetText(string url)
    {
        var uri = ValidateHttpUrl(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response);
    }

    public string HttpPostJson(string url, string jsonBody)
    {
        var uri = ValidateHttpUrl(url);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json")
        };
        using var response = SharedHttp.Send(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        return ReadBoundedResponseString(response);
    }

    private static string ReadBoundedResponseString(HttpResponseMessage response)
    {
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > MaxNetworkResponseBytes)
            throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");

        using var stream = response.Content.ReadAsStream();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int totalRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalRead += read;
            if (totalRead > MaxNetworkResponseBytes)
                throw new InvalidOperationException($"HTTP response exceeds the {MaxNetworkResponseBytes / (1024 * 1024)} MB limit.");
            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public string GetPluginDataDir(string pluginId)
    {
        var safeId = SanitizePluginFolderName(pluginId);
        var dir = Path.Combine(ZenithPaths.PluginsDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public string ReadFileText(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        return File.ReadAllText(path, Encoding.UTF8);
    }

    public void WriteFileText(string path, string content)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("File path cannot be empty.", nameof(path));
        AtomicFileWriter.WriteAllText(path, content ?? string.Empty);
    }

    public void CreateDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Directory path cannot be empty.", nameof(path));
        Directory.CreateDirectory(path);
    }

    public void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            throw new ArgumentException("Source directory cannot be empty.", nameof(sourceDir));
        if (string.IsNullOrWhiteSpace(targetDir))
            throw new ArgumentException("Target directory cannot be empty.", nameof(targetDir));

        var fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!Directory.Exists(fullSource))
            throw new DirectoryNotFoundException($"Source directory not found: {fullSource}");

        if (fullTarget.Equals(fullSource, StringComparison.OrdinalIgnoreCase) ||
            fullTarget.StartsWith(fullSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Cannot copy a directory into itself or its subdirectory.");
        }

        CopyDirectoryRecursive(fullSource, fullTarget, overwrite);
    }

    public void ZipDirectory(string sourceDir, string zipFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            throw new ArgumentException("Source directory cannot be empty.", nameof(sourceDir));
        if (string.IsNullOrWhiteSpace(zipFilePath))
            throw new ArgumentException("Zip file path cannot be empty.", nameof(zipFilePath));

        var fullSource = Path.GetFullPath(sourceDir);
        if (!Directory.Exists(fullSource))
            throw new DirectoryNotFoundException($"Source directory not found: {fullSource}");

        var fullZip = Path.GetFullPath(zipFilePath);
        var parentDir = Path.GetDirectoryName(fullZip);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempZip = $"{fullZip}.{Guid.NewGuid():N}.tmp";
        try
        {
            ZipFile.CreateFromDirectory(fullSource, tempZip, CompressionLevel.Optimal, includeBaseDirectory: false);
            FileRetry.MoveFile(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { /* ignore temp cleanup failure */ }
            }
            throw;
        }
    }

    public IReadOnlyList<string> ListDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return Array.Empty<string>();

        return Directory.EnumerateFileSystemEntries(path)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Dictionary<string, JsonElement> LoadPluginConfig(string pluginId)
    {
        var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
        if (!File.Exists(configPath))
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        try
        {
            var json = File.ReadAllText(configPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new Dictionary<string, JsonElement>(StringComparer.Ordinal);

            var parsed = JsonSerializer.Deserialize(json, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
            return parsed != null
                ? new Dictionary<string, JsonElement>(parsed, StringComparer.Ordinal)
                : new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Plugin:{pluginId}] Failed to load config.json ({ex.Message}); using defaults.");
            return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        }
    }

    public void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values)
    {
        var configPath = Path.Combine(GetPluginDataDir(pluginId), "config.json");
        var json = JsonSerializer.Serialize(values, Models.LauncherJsonContext.Default.DictionaryStringJsonElement);
        AtomicFileWriter.WriteAllText(configPath, json);
    }

    public void NotifyConfigUpdated(string pluginId, string key, JsonElement value) =>
        _onConfigUpdated?.Invoke(pluginId, key, value);

    public Window? GetMainWindow()
    {
        if (_getMainWindow != null)
            return _getMainWindow();

        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }

    public void OpenInstanceFolder(string instanceId, string? subfolder = null)
    {
        var targetPath = ResolveSafeInstanceFolderPath(instanceId, subfolder);
        FolderOpener.EnsureAndOpen(targetPath);
    }

    internal string ResolveSafeInstanceFolderPath(string instanceId, string? subfolder)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Instance ID cannot be empty.", nameof(instanceId));

        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Instance '{instanceId}' not found.");

        if (string.IsNullOrWhiteSpace(inst.Path))
            throw new InvalidOperationException($"Instance '{inst.Name}' has no valid directory path.");

        var root = Path.GetFullPath(inst.Path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(subfolder))
            return root;

        var combined = Path.GetFullPath(Path.Combine(root, subfolder.Trim().TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.Equals(combined, root, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Subfolder '{subfolder}' escapes instance directory.");
        }

        return combined;
    }

    public async Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000)
    {
        if (string.IsNullOrWhiteSpace(host))
            return new PluginServerPingResult { Success = false, Error = "Host is empty." };

        var clampedPort = port is > 0 and < 65536 ? port : 25565;
        var clampedTimeout = Math.Clamp(timeoutMs, 500, 10000);
        var hostArg = host.Contains(':') ? host.Trim() : $"{host.Trim()}:{clampedPort}";
        var res = await MinecraftServerPinger.PingAsync(hostArg, clampedTimeout).ConfigureAwait(false);
        if (res == null)
            return new PluginServerPingResult { Success = false, Error = "Server unreachable or timed out." };

        return new PluginServerPingResult
        {
            Success = true,
            Motd = res.Motd,
            Version = res.Version,
            OnlinePlayers = res.Online,
            MaxPlayers = res.Max,
            LatencyMs = res.LatencyMs
        };
    }

    public void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor)
        => _slotRegistry?.RegisterSidebarPage("host", descriptor);

    public void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor)
        => _slotRegistry?.RegisterHomeWidget("host", descriptor);

    public void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor)
        => _slotRegistry?.RegisterInstanceTab("host", descriptor);

    public void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor)
        => _slotRegistry?.RegisterInstanceAction("host", descriptor);

    public void RegisterOverlayControl(PluginOverlayDescriptor descriptor)
        => _slotRegistry?.RegisterOverlayControl("host", descriptor);

    public void UnregisterUiSlot(string slotId)
        => _slotRegistry?.UnregisterSlot("host", slotId);

    public static Uri ValidateHttpUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only http:// and https:// URLs are supported.", nameof(url));
        }
        return uri;
    }

    internal static string SanitizePluginFolderName(string pluginId)
    {
        var raw = string.IsNullOrWhiteSpace(pluginId) ? "plugin" : pluginId.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var result = sb.ToString().Trim('.', ' ');
        return string.IsNullOrWhiteSpace(result) ? "plugin" : result;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwrite)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub, overwrite);
        }
    }
}

/// <summary>
/// Per-plugin capability-enforcing host decorator bound irreversibly in C# to one plugin ID.
/// Prevents obfuscation or dynamic property lookups from bypassing permission checks.
/// </summary>
internal sealed class PluginScopedHost : IPluginHost
{
    private readonly string _pluginId;
    private readonly PluginHostBridge _inner;
    private readonly Func<string, string, bool> _hasPermission;
    private readonly Action<string, string, string, PluginAuditOutcome> _recordAudit;
    private readonly PluginUiSlotRegistry? _slotRegistry;
    private readonly bool _isFullTrust;

    public PluginScopedHost(
        string pluginId,
        PluginHostBridge inner,
        Func<string, string, bool> hasPermission,
        Action<string, string, string, PluginAuditOutcome> recordAudit,
        PluginUiSlotRegistry? slotRegistry = null,
        bool isFullTrust = false)
    {
        _pluginId = pluginId;
        _inner = inner;
        _hasPermission = hasPermission;
        _recordAudit = recordAudit;
        _slotRegistry = slotRegistry;
        _isFullTrust = isFullTrust;
    }

    public string LauncherVersion => _inner.LauncherVersion;
    public string PluginsDirectory => _inner.PluginsDirectory;

    public IReadOnlyList<PluginInstanceInfo> GetInstances() => _inner.GetInstances();
    public PluginInstanceInfo? GetSelectedInstance() => _inner.GetSelectedInstance();
    public PluginInstanceInfo? GetInstanceById(string instanceId) => _inner.GetInstanceById(instanceId);
    public PluginAccountInfo? GetActiveAccount() => _inner.GetActiveAccount();

    public IReadOnlyList<PluginAccountListEntry> ListAccounts()
    {
        EnsurePermission(PluginPermissions.AccountsManage, "accounts.list", "List launcher accounts");
        return _inner.ListAccountsInternal();
    }

    public PluginAccountListEntry AddOfflineAccount(string username)
    {
        EnsurePermission(PluginPermissions.AccountsManage, "accounts.addOffline", $"Add offline account '{username}'");
        return _inner.AddOfflineAccountInternal(username);
    }

    public bool SetActiveAccount(string idOrUsername)
    {
        EnsurePermission(PluginPermissions.AccountsManage, "accounts.setActive", $"Set active account '{idOrUsername}'");
        return _inner.SetActiveAccountInternal(idOrUsername);
    }

    public bool RemoveOfflineAccount(string idOrUsername)
    {
        EnsurePermission(PluginPermissions.AccountsManage, "accounts.removeOffline", $"Remove offline account '{idOrUsername}'");
        try
        {
            return _inner.RemoveOfflineAccountInternal(idOrUsername);
        }
        catch (UnauthorizedAccessException ex)
        {
            _recordAudit(_pluginId, "accounts.removeOffline", ex.Message, PluginAuditOutcome.Denied);
            throw;
        }
    }

    public void ShowToast(string message) => _inner.ShowToast(message);
    public void ShowDialog(string title, string message) => _inner.ShowDialog(title, message);
    public void CopyTextToClipboard(string text) => _inner.CopyTextToClipboard(text);
    public void LogInfo(string pluginId, string message) => _inner.LogInfo(_pluginId, message);
    public void LogWarn(string pluginId, string message) => _inner.LogWarn(_pluginId, message);
    public void LogError(string pluginId, string message) => _inner.LogError(_pluginId, message);

    public string HttpGetText(string url)
    {
        var uri = PluginHostBridge.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.get", $"GET {uri.Host}{uri.AbsolutePath}");
        return _inner.HttpGetText(url);
    }

    public string HttpPostJson(string url, string jsonBody)
    {
        var uri = PluginHostBridge.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.postJson", $"POST {uri.Host}{uri.AbsolutePath}");
        return _inner.HttpPostJson(url, jsonBody);
    }

    public string GetPluginDataDir(string pluginId) => _inner.GetPluginDataDir(_pluginId);

    public bool FileExists(string path)
    {
        EnforcePathAccess(path, "fs.exists", isDirectoryContainerOp: false, logWhenAllowed: false);
        return _inner.FileExists(path);
    }

    public bool DirectoryExists(string path)
    {
        EnforcePathAccess(path, "fs.dirExists", isDirectoryContainerOp: false, logWhenAllowed: false);
        return _inner.DirectoryExists(path);
    }

    public string ReadFileText(string path)
    {
        EnforcePathAccess(path, "fs.readText", isDirectoryContainerOp: false, logWhenAllowed: true);
        return _inner.ReadFileText(path);
    }

    public void WriteFileText(string path, string content)
    {
        EnforcePathAccess(path, "fs.writeText", isDirectoryContainerOp: false, logWhenAllowed: true);
        _inner.WriteFileText(path, content);
    }

    public void CreateDirectory(string path)
    {
        EnforcePathAccess(path, "fs.createDir", isDirectoryContainerOp: false, logWhenAllowed: false);
        _inner.CreateDirectory(path);
    }

    public void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true)
    {
        EnforcePathAccess(sourceDir, "fs.copyDir", isDirectoryContainerOp: true, logWhenAllowed: true);
        EnforcePathAccess(targetDir, "fs.copyDir", isDirectoryContainerOp: false, logWhenAllowed: true);
        _inner.CopyDirectory(sourceDir, targetDir, overwrite);
    }

    public void ZipDirectory(string sourceDir, string zipFilePath)
    {
        EnforcePathAccess(sourceDir, "fs.zipDir", isDirectoryContainerOp: true, logWhenAllowed: true);
        EnforcePathAccess(zipFilePath, "fs.zipDir", isDirectoryContainerOp: false, logWhenAllowed: true);
        _inner.ZipDirectory(sourceDir, zipFilePath);
    }

    public IReadOnlyList<string> ListDirectory(string path)
    {
        EnforcePathAccess(path, "fs.listDir", isDirectoryContainerOp: false, logWhenAllowed: false);
        return _inner.ListDirectory(path);
    }

    public Dictionary<string, JsonElement> LoadPluginConfig(string pluginId) => _inner.LoadPluginConfig(_pluginId);
    public void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values) => _inner.SavePluginConfig(_pluginId, values);
    public void NotifyConfigUpdated(string pluginId, string key, JsonElement value) => _inner.NotifyConfigUpdated(_pluginId, key, value);

    public Window? GetMainWindow()
    {
        if (!_isFullTrust)
            return null;

        return _inner.GetMainWindow();
    }

    public void OpenInstanceFolder(string instanceId, string? subfolder = null)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.FsInstances, "instances.openFolder", $"Open '{instanceId}'/{subfolder}");

        _inner.OpenInstanceFolder(instanceId, subfolder);
    }

    public Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.Network, "minecraft.pingServer", $"{host}:{port}");

        return _inner.PingMinecraftServerAsync(host, port, timeoutMs);
    }

    public void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor)
        => _slotRegistry?.RegisterSidebarPage(_pluginId, descriptor);

    public void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor)
        => _slotRegistry?.RegisterHomeWidget(_pluginId, descriptor);

    public void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor)
        => _slotRegistry?.RegisterInstanceTab(_pluginId, descriptor);

    public void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor)
        => _slotRegistry?.RegisterInstanceAction(_pluginId, descriptor);

    public void RegisterOverlayControl(PluginOverlayDescriptor descriptor)
    {
        if (!_isFullTrust)
        {
            _recordAudit(_pluginId, "ui.overlay", $"Denied overlay '{descriptor.Id}' (managed .dll only)", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException("Overlay UI controls are only supported for managed .NET (.dll) plugins.");
        }

        _slotRegistry?.RegisterOverlayControl(_pluginId, descriptor);
    }

    public void UnregisterUiSlot(string slotId)
        => _slotRegistry?.UnregisterSlot(_pluginId, slotId);

    private void EnsurePermission(string permission, string action, string detail)
    {
        if (_isFullTrust || _hasPermission(_pluginId, permission))
        {
            _recordAudit(_pluginId, action, detail, PluginAuditOutcome.Allowed);
            return;
        }

        _recordAudit(_pluginId, action, $"{detail} (missing {permission})", PluginAuditOutcome.Denied);
        throw new UnauthorizedAccessException($"Plugin '{_pluginId}' lacks required permission '{permission}' for '{action}'.");
    }

    private void EnforcePathAccess(string rawPath, string action, bool isDirectoryContainerOp, bool logWhenAllowed)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ArgumentException("Path cannot be empty.", nameof(rawPath));

        if (_isFullTrust)
            return;

        var fullPath = NormalizePath(rawPath);
        var resolvedTarget = ResolveLinkTargetIfPresent(fullPath);

        if (IsProtectedSecretTarget(fullPath, isDirectoryContainerOp) ||
            (resolvedTarget != null && IsProtectedSecretTarget(resolvedTarget, isDirectoryContainerOp)))
        {
            _recordAudit(_pluginId, action, $"Blocked protected path '{Path.GetFileName(fullPath)}'", PluginAuditOutcome.Denied);
            LauncherLog.Warn($"[Plugin:{_pluginId}] Security block on protected path '{fullPath}' ({action}).");
            throw new UnauthorizedAccessException($"Access to protected launcher path '{fullPath}' is forbidden.");
        }

        var ownDataDir = NormalizePath(_inner.GetPluginDataDir(_pluginId));
        if (IsPathWithin(fullPath, ownDataDir) && (resolvedTarget == null || IsPathWithin(resolvedTarget, ownDataDir)))
            return;

        if (IsWithinAnyInstanceDirectory(fullPath) && (resolvedTarget == null || IsWithinAnyInstanceDirectory(resolvedTarget)))
        {
            if (_hasPermission(_pluginId, PluginPermissions.FsInstances) || _hasPermission(_pluginId, PluginPermissions.FsFull))
            {
                if (logWhenAllowed)
                    _recordAudit(_pluginId, action, fullPath, PluginAuditOutcome.Allowed);
                return;
            }

            _recordAudit(_pluginId, action, $"{fullPath} (missing {PluginPermissions.FsInstances})", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException($"Plugin '{_pluginId}' requires '{PluginPermissions.FsInstances}' to access '{fullPath}'.");
        }

        if (_hasPermission(_pluginId, PluginPermissions.FsFull))
        {
            if (logWhenAllowed)
                _recordAudit(_pluginId, action, fullPath, PluginAuditOutcome.Allowed);
            return;
        }

        _recordAudit(_pluginId, action, $"{fullPath} (missing {PluginPermissions.FsFull})", PluginAuditOutcome.Denied);
        throw new UnauthorizedAccessException($"Plugin '{_pluginId}' requires '{PluginPermissions.FsFull}' to access '{fullPath}'.");
    }

    private bool IsWithinAnyInstanceDirectory(string fullPath)
    {
        var defaultInstancesDir = NormalizePath(Path.Combine(ZenithPaths.AppDataDir, "instances"));
        if (IsPathWithin(fullPath, defaultInstancesDir))
            return true;

        foreach (var inst in _inner.GetInstances())
        {
            if (string.IsNullOrWhiteSpace(inst.Path))
                continue;

            var instRoot = NormalizePath(inst.Path);
            if (IsPathWithin(fullPath, instRoot))
                return true;
        }

        return false;
    }

    private static bool IsProtectedSecretTarget(string fullPath, bool isDirectoryContainerOp)
    {
        var accountsPath = NormalizePath(ZenithPaths.AccountsFilePath);
        var statePath = NormalizePath(ZenithPaths.PluginsStateFilePath);

        if (string.Equals(fullPath, accountsPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fullPath, statePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Prevent copying/zipping a parent folder (e.g. AppDataDir) that directly contains protected files
        if (isDirectoryContainerOp)
        {
            if (IsPathWithin(accountsPath, fullPath) || IsPathWithin(statePath, fullPath))
                return true;
        }

        return false;
    }

    private static string? ResolveLinkTargetIfPresent(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                var info = new FileInfo(fullPath);
                if (!string.IsNullOrEmpty(info.LinkTarget))
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                        return NormalizePath(target.FullName);
                }
            }
            else if (Directory.Exists(fullPath))
            {
                var dir = new DirectoryInfo(fullPath);
                if (!string.IsNullOrEmpty(dir.LinkTarget))
                {
                    var target = dir.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                        return NormalizePath(target.FullName);
                }
            }
        }
        catch
        {
            // Fall back cleanly if link metadata cannot be inspected
        }
        return null;
    }

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsPathWithin(string candidate, string root)
    {
        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
