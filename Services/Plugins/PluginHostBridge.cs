using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Shared host implementation backing plugin capabilities, account operations, HTTP limits, and protected paths.
/// </summary>
public sealed class PluginHostBridge : IPluginHost
{
    public const int MaxNetworkResponseBytes = PluginHostHttpOperations.MaxNetworkResponseBytes;

    private readonly IInstanceService _instanceService;
    private readonly IAccountService _accountService;
    private readonly Action<string>? _showToast;
    private readonly Action<string, string>? _showDialog;
    private readonly Action<string>? _copyToClipboard;
    private readonly Action<string, string, JsonElement>? _onConfigUpdated;
    private readonly Action? _onAccountsChanged;
    private readonly Func<string>? _getLauncherVersion;
    private readonly Func<Window?>? _getMainWindow;
    private readonly Func<string, PluginLaunchOptions?, Task<bool>>? _launchInstance;
    private readonly Func<string, bool>? _killInstance;
    private readonly Action<string, string?>? _openInstanceSettings;
    private readonly Action<string>? _onInstanceMutated;
    private PluginUiSlotRegistry? _slotRegistry;
    private PluginServiceRegistry? _serviceRegistry;
    private PluginModalCoordinator? _modalCoordinator;
    private PluginThemeAndStyleService? _themeService;
    private PluginVisualPatchService? _visualPatchService;
    private bool _ownsThemeService;

    public PluginHostBridge(
        IInstanceService instanceService,
        IAccountService accountService,
        Action<string>? showToast = null,
        Action<string, string>? showDialog = null,
        Action<string>? copyToClipboard = null,
        Action<string, string, JsonElement>? onConfigUpdated = null,
        Action? onAccountsChanged = null,
        Func<string>? getLauncherVersion = null,
        Func<Window?>? getMainWindow = null,
        Func<string, PluginLaunchOptions?, Task<bool>>? launchInstance = null,
        Func<string, bool>? killInstance = null,
        Action<string, string?>? openInstanceSettings = null,
        Action<string>? onInstanceMutated = null)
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
        _launchInstance = launchInstance;
        _killInstance = killInstance;
        _openInstanceSettings = openInstanceSettings;
        _onInstanceMutated = onInstanceMutated;
    }

    internal void AttachSlotRegistry(PluginUiSlotRegistry registry) => _slotRegistry = registry;

    internal PluginServiceRegistry ServiceRegistry => _serviceRegistry ??= CreateDefaultServiceRegistry();

    internal PluginModalCoordinator ModalCoordinator => _modalCoordinator ??= new PluginModalCoordinator();

    internal PluginThemeAndStyleService ThemeService
    {
        get
        {
            if (_themeService == null)
            {
                _themeService = new PluginThemeAndStyleService();
                _ownsThemeService = true;
            }
            return _themeService;
        }
    }

    internal PluginVisualPatchService VisualPatchService => _visualPatchService ??= new PluginVisualPatchService();

    public IServiceProvider Services => ServiceRegistry;

    internal void AttachV2Services(
        PluginServiceRegistry? serviceRegistry,
        PluginModalCoordinator? modalCoordinator,
        PluginThemeAndStyleService? themeService,
        PluginVisualPatchService? visualPatchService)
    {
        if (serviceRegistry != null)
            _serviceRegistry = serviceRegistry;
        if (modalCoordinator != null)
            _modalCoordinator = modalCoordinator;
        if (themeService != null)
        {
            if (_ownsThemeService)
                _themeService?.Dispose();
            _themeService = themeService;
            _ownsThemeService = false;
        }
        if (visualPatchService != null)
            _visualPatchService = visualPatchService;
    }

    internal void DisposeOwnedV2Services()
    {
        if (_ownsThemeService)
        {
            _themeService?.Dispose();
            _themeService = null;
            _ownsThemeService = false;
        }
    }

    private PluginServiceRegistry CreateDefaultServiceRegistry()
    {
        var registry = new PluginServiceRegistry();
        registry.Register(_instanceService);
        registry.Register(_accountService);
        registry.Register<IPluginHost>(this);
        registry.RegisterFactory<Window>(GetMainWindow);
        return registry;
    }

    public string LauncherVersion => _getLauncherVersion?.Invoke() ??
        (typeof(PluginHostBridge).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public string PluginsDirectory => ZenithPaths.PluginsDir;
    public string CurrentLanguage => L10n.CurrentLanguage;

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

    public IReadOnlyList<PluginAccountListEntry> ListAccounts() => ListAccountsInternal();
    public PluginAccountListEntry AddOfflineAccount(string username) => AddOfflineAccountInternal(username);
    public bool SetActiveAccount(string idOrUsername) => SetActiveAccountInternal(idOrUsername);
    public bool RemoveOfflineAccount(string idOrUsername) => RemoveOfflineAccountInternal(idOrUsername);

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

    public string HttpGetText(string url) => PluginHostHttpOperations.HttpGetText(url);
    public string HttpPostJson(string url, string jsonBody) => PluginHostHttpOperations.HttpPostJson(url, jsonBody);
    public Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default) =>
        PluginHostHttpOperations.SendHttpAsync(options, ct);
    public Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default) =>
        PluginHostHttpOperations.DownloadFileAsync(url, destPath, ct);

    public string GetPluginDataDir(string pluginId) => PluginHostFsOperations.GetPluginDataDir(pluginId);
    public bool FileExists(string path) => PluginHostFsOperations.FileExists(path);
    public bool DirectoryExists(string path) => PluginHostFsOperations.DirectoryExists(path);
    public string ReadFileText(string path) => PluginHostFsOperations.ReadFileText(path);
    public void WriteFileText(string path, string content) => PluginHostFsOperations.WriteFileText(path, content);
    public void CreateDirectory(string path) => PluginHostFsOperations.CreateDirectory(path);
    public void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true) =>
        PluginHostFsOperations.CopyDirectory(sourceDir, targetDir, overwrite);
    public void ZipDirectory(string sourceDir, string zipFilePath) =>
        PluginHostFsOperations.ZipDirectory(sourceDir, zipFilePath);
    public void DeleteFile(string path) => PluginHostFsOperations.DeleteFile(path);
    public void DeleteDirectory(string path, bool recursive = true) => PluginHostFsOperations.DeleteDirectory(path, recursive);
    public void MovePath(string sourcePath, string destPath, bool overwrite = true) =>
        PluginHostFsOperations.MovePath(sourcePath, destPath, overwrite);
    public void UnzipArchive(string zipPath, string destDir, bool overwrite = true) =>
        PluginHostFsOperations.UnzipArchive(zipPath, destDir, overwrite);
    public IReadOnlyList<string> ListDirectory(string path) => PluginHostFsOperations.ListDirectory(path);

    public Dictionary<string, JsonElement> LoadPluginConfig(string pluginId) =>
        PluginHostFsOperations.LoadPluginConfig(pluginId);
    public void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values) =>
        PluginHostFsOperations.SavePluginConfig(pluginId, values);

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

    public IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId)
    {
        var modsDir = ResolveSafeInstanceFolderPath(instanceId, "mods");
        if (!Directory.Exists(modsDir))
            return Array.Empty<PluginModInfo>();

        var result = new List<PluginModInfo>();
        foreach (var file in Directory.EnumerateFiles(modsDir, "*", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(file);
            bool isDisabled = fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            bool isJar = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!isJar && !isDisabled)
                continue;

            var fallbackName = isDisabled
                ? fileName[..^".jar.disabled".Length]
                : fileName[..^".jar".Length];

            ModMetaReader.TryReadModInfo(file, out var modId, out var modName, out var modVersion);
            result.Add(new PluginModInfo
            {
                FileName = fileName,
                Id = modId,
                Name = !string.IsNullOrWhiteSpace(modName) ? modName! : (!string.IsNullOrWhiteSpace(modId) ? modId : fallbackName),
                Version = modVersion ?? string.Empty,
                IsEnabled = !isDisabled
            });
        }

        return result;
    }

    public PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return null;

        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (inst == null)
            return null;

        var globalCfg = LauncherConfigData.Load();
        return new PluginInstanceSettingsInfo
        {
            InstanceId = inst.Id,
            EffectiveRamMb = inst.RamMb ?? (globalCfg.RamMb > 0 ? globalCfg.RamMb : 4096),
            InstanceRamMb = inst.RamMb,
            GlobalRamMb = globalCfg.RamMb > 0 ? globalCfg.RamMb : 4096,
            MinRamMb = inst.MinRamMb ?? (globalCfg.MinRamMb > 0 ? globalCfg.MinRamMb : 512),
            JavaMode = !string.IsNullOrWhiteSpace(inst.JavaMode) ? inst.JavaMode! : (globalCfg.JavaMode ?? "Recommended"),
            CustomJavaPath = inst.CustomJavaPath ?? globalCfg.CustomJavaPath ?? string.Empty,
            EffectiveJvmArgs = !string.IsNullOrWhiteSpace(inst.JvmArgs) ? inst.JvmArgs! : (globalCfg.JvmArgs ?? string.Empty),
            InstanceJvmArgs = inst.JvmArgs,
            SystemMemoryMb = GetSystemMemoryMb()
        };
    }

    public async Task<bool> UpdateInstanceSettingsAsync(string instanceId, PluginInstanceSettingsUpdate update)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || update == null)
            return false;

        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (inst == null)
            return false;

        bool changed = false;

        if (update.RamMb.HasValue)
        {
            int maxAllowed = Math.Max(4096, Math.Min(65536, GetSystemMemoryMb()));
            inst.RamMb = Math.Clamp(update.RamMb.Value, 512, maxAllowed);
            changed = true;
        }

        if (update.ResetJavaToRecommended)
        {
            inst.CustomJavaPath = null;
            inst.JavaMode = "Recommended";
            changed = true;
        }

        if (update.ClearInstanceJvmArgs)
        {
            if (inst.JvmArgs != null)
            {
                inst.JvmArgs = null;
                changed = true;
            }
        }
        else if (update.RemoveJvmArgTokens is { Count: > 0 } && !string.IsNullOrWhiteSpace(inst.JvmArgs))
        {
            var removals = update.RemoveJvmArgTokens
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToArray();
            if (removals.Length > 0)
            {
                var tokens = inst.JvmArgs
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Where(tok => !removals.Any(r => string.Equals(tok, r, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var nextArgs = tokens.Length == 0 ? null : string.Join(' ', tokens);
                if (!string.Equals(inst.JvmArgs, nextArgs, StringComparison.Ordinal))
                {
                    inst.JvmArgs = nextArgs;
                    changed = true;
                }
            }
        }

        if (!changed)
            return false;

        await _instanceService.SaveInstanceAsync(inst).ConfigureAwait(false);
        _onInstanceMutated?.Invoke(inst.Id);
        return true;
    }

    public async Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(modFileName))
            return false;

        var cleanFile = modFileName.Trim();
        if (cleanFile.Contains('/') || cleanFile.Contains('\\') || cleanFile.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid mod file name.", nameof(modFileName));

        var modsDir = ResolveSafeInstanceFolderPath(instanceId, "mods");
        if (!Directory.Exists(modsDir))
            return false;

        var baseJarName = cleanFile.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? cleanFile[..^".disabled".Length]
            : cleanFile;
        if (!baseJarName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            return false;

        var enabledPath = Path.Combine(modsDir, baseJarName);
        var disabledPath = Path.Combine(modsDir, baseJarName + ".disabled");
        var destPath = enabled ? enabledPath : disabledPath;
        var sourcePath = File.Exists(Path.Combine(modsDir, cleanFile))
            ? Path.Combine(modsDir, cleanFile)
            : (File.Exists(disabledPath) ? disabledPath : enabledPath);

        if (!File.Exists(sourcePath))
            return false;

        if (string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
            return true;

        FileRetry.MoveFile(sourcePath, destPath, overwrite: true);
        _onInstanceMutated?.Invoke(instanceId.Trim());
        await Task.CompletedTask;
        return true;
    }

    public void OpenInstanceSettings(string instanceId, string? tab = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return;

        _openInstanceSettings?.Invoke(instanceId.Trim(), tab);
    }

    private static int GetSystemMemoryMb()
    {
        try
        {
            var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (bytes > 0)
                return (int)Math.Clamp(bytes / (1024L * 1024L), 2048, 131072);
        }
        catch { /* fallback */ }
        return 8192;
    }

    public Task<bool> LaunchInstanceAsync(string instanceId, PluginLaunchOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Instance ID cannot be empty.", nameof(instanceId));

        if (_launchInstance == null)
            return Task.FromResult(false);

        return _launchInstance(instanceId.Trim(), options);
    }

    public bool KillInstance(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || _killInstance == null)
            return false;

        return _killInstance(instanceId.Trim());
    }

    public void SetDiscordOverride(string? details, string? state) =>
        SetDiscordOverrideInternal("host", details, state);

    public void ClearDiscordOverride() =>
        ClearDiscordOverrideInternal("host");

    internal void SetDiscordOverrideInternal(string pluginId, string? details, string? state) =>
        DiscordPresenceService.SetPluginOverride(pluginId, details, state);

    internal void ClearDiscordOverrideInternal(string pluginId) =>
        DiscordPresenceService.ClearPluginOverride(pluginId);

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

    public void UpdateSlotTitle(string slotId, string title)
        => _slotRegistry?.UpdateSlotTitle("host", slotId, title);

    public void UnregisterUiSlot(string slotId)
        => _slotRegistry?.UnregisterSlot("host", slotId);

    public static Uri ValidateHttpUrl(string url) => PluginHostHttpOperations.ValidateHttpUrl(url);

    internal static string SanitizePluginFolderName(string pluginId) =>
        PluginHostFsOperations.SanitizePluginFolderName(pluginId);
}
