using System;
using System.Collections.Generic;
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
    private readonly PluginHostInstanceOperations _instanceOps;
    private readonly Action<string>? _showToast;
    private readonly Action<string, string?>? _showToastWithTone;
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
    private CatalogModResolverService? _catalogResolver;
    private JavaInventoryService? _javaInventory;
    private PluginHostCatalogOperations? _catalogOps;
    private AiCrashDoctorService? _aiCrashDoctor;
    private bool _ownsThemeService;
    private bool _ownsAiCrashDoctor;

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
        Action<string>? onInstanceMutated = null,
        Func<string, bool>? openFile = null,
        ICatalogHttpClient? catalogHttpClient = null,
        JavaInventoryService? javaInventory = null,
        Action<string, string?>? showToastWithTone = null)
    {
        _instanceService = instanceService ?? throw new ArgumentNullException(nameof(instanceService));
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _showToast = showToast;
        _showToastWithTone = showToastWithTone;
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
        _instanceOps = new PluginHostInstanceOperations(_instanceService, _onInstanceMutated, openFile);
        if (catalogHttpClient != null)
            _catalogResolver = new CatalogModResolverService(catalogHttpClient);
        if (javaInventory != null)
            _javaInventory = javaInventory;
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

    internal CatalogModResolverService CatalogResolver => _catalogResolver ??= new CatalogModResolverService();

    internal JavaInventoryService JavaInventory => _javaInventory ??= new JavaInventoryService();

    internal PluginHostCatalogOperations CatalogOperations =>
        _catalogOps ??= new PluginHostCatalogOperations(_instanceOps, CatalogResolver, JavaInventory, _onInstanceMutated);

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

    internal void AttachCatalogServices(
        CatalogModResolverService? catalogResolver,
        JavaInventoryService? javaInventory)
    {
        if (catalogResolver != null)
            _catalogResolver = catalogResolver;
        if (javaInventory != null)
            _javaInventory = javaInventory;
        _catalogOps = null;
    }

    internal AiCrashDoctorService AiCrashDoctor
    {
        get
        {
            if (_aiCrashDoctor == null)
            {
                _aiCrashDoctor = new AiCrashDoctorService();
                _ownsAiCrashDoctor = true;
            }
            return _aiCrashDoctor;
        }
    }

    internal void AttachAiCrashDoctorService(AiCrashDoctorService? service)
    {
        if (ReferenceEquals(_aiCrashDoctor, service))
            return;
        if (_ownsAiCrashDoctor)
            _aiCrashDoctor?.Dispose();
        _aiCrashDoctor = service;
        _ownsAiCrashDoctor = false;
    }

    internal void DisposeOwnedV2Services()
    {
        if (_ownsThemeService)
        {
            _themeService?.Dispose();
            _themeService = null;
            _ownsThemeService = false;
        }
        if (_ownsAiCrashDoctor)
        {
            _aiCrashDoctor?.Dispose();
            _aiCrashDoctor = null;
            _ownsAiCrashDoctor = false;
        }
    }

    private PluginServiceRegistry CreateDefaultServiceRegistry()
    {
        var registry = new PluginServiceRegistry();
        registry.RegisterPipeline(_instanceService);
        registry.RegisterPipeline(_accountService);
        registry.Register(VisualPatchService);
        registry.Register(new Catalog.ContentProviders());
        registry.Register<IPluginHost>(this);
        registry.Register(CatalogResolver);
        registry.Register(JavaInventory);
        registry.Register<IPluginJavaService>(JavaInventory);
        registry.RegisterFactory<Window>(GetMainWindow);
        return registry;
    }

    public string LauncherVersion => _getLauncherVersion?.Invoke() ??
        (typeof(PluginHostBridge).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public string PluginsDirectory => ZenithPaths.PluginsDir;
    public string CurrentLanguage => L10n.CurrentLanguage;

    public IReadOnlyList<PluginInstanceInfo> GetInstances() => _instanceOps.GetInstances();
    public PluginInstanceInfo? GetSelectedInstance() => _instanceOps.GetSelectedInstance();
    public PluginInstanceInfo? GetInstanceById(string instanceId) => _instanceOps.GetInstanceById(instanceId);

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

        var acc = _accountService.AddOfflineAccount(username.Trim());
        PluginUiDispatch.Run(() => _onAccountsChanged?.Invoke());
        return new PluginAccountListEntry
        {
            Id = acc.Id,
            Username = acc.Username,
            AccountType = acc.Type.ToString(),
            IsActive = _accountService.GetActiveAccount()?.Id == acc.Id
        };
    }

    internal bool SetActiveAccountInternal(string idOrUsername)
    {
        if (string.IsNullOrWhiteSpace(idOrUsername))
            return false;

        var target = FindAccountByIdOrUsername(idOrUsername.Trim());
        if (target == null)
            return false;

        try { _accountService.SetActiveAccount(target.Id); }
        catch (OperationCanceledException) { return false; }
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

        try { _accountService.RemoveAccount(target.Id); }
        catch (OperationCanceledException) { return false; }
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

    public void ShowToast(string message) => ShowToast(message, null);

    public void ShowToast(string message, string? tone)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        PluginUiDispatch.Run(() =>
        {
            if (_showToastWithTone != null)
                _showToastWithTone.Invoke(message, tone);
            else
                _showToast?.Invoke(message);
        });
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

    public void LogInfo(string pluginId, string message) => LauncherLog.Info($"[Plugin:{pluginId}] {message}");
    public void LogWarn(string pluginId, string message) => LauncherLog.Warn($"[Plugin:{pluginId}] {message}");
    public void LogError(string pluginId, string message) => LauncherLog.Error($"[Plugin:{pluginId}] {message}");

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
    public void ZipDirectory(string sourceDir, string zipFilePath) => PluginHostFsOperations.ZipDirectory(sourceDir, zipFilePath);
    public void DeleteFile(string path) => PluginHostFsOperations.DeleteFile(path);
    public void DeleteDirectory(string path, bool recursive = true) => PluginHostFsOperations.DeleteDirectory(path, recursive);
    public void MovePath(string sourcePath, string destPath, bool overwrite = true) =>
        PluginHostFsOperations.MovePath(sourcePath, destPath, overwrite);
    public void UnzipArchive(string zipPath, string destDir, bool overwrite = true) =>
        PluginHostFsOperations.UnzipArchive(zipPath, destDir, overwrite);
    public IReadOnlyList<string> ListDirectory(string path) => PluginHostFsOperations.ListDirectory(path);

    public Dictionary<string, JsonElement> LoadPluginConfig(string pluginId) => PluginHostFsOperations.LoadPluginConfig(pluginId);
    public void SavePluginConfig(string pluginId, Dictionary<string, JsonElement> values) =>
        PluginHostFsOperations.SavePluginConfig(pluginId, values);
    public void NotifyConfigUpdated(string pluginId, string key, JsonElement value) => _onConfigUpdated?.Invoke(pluginId, key, value);

    public Window? GetMainWindow()
    {
        if (_getMainWindow != null)
            return _getMainWindow();

        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }

    public void OpenInstanceFolder(string instanceId, string? subfolder = null) => _instanceOps.OpenInstanceFolder(instanceId, subfolder);
    public bool OpenInstanceFile(string instanceId, string relativePath) => _instanceOps.OpenInstanceFile(instanceId, relativePath);
    public IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId) => _instanceOps.GetInstanceMods(instanceId);
    public PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId) => _instanceOps.GetInstanceSettings(instanceId);
    public Task<bool> UpdateInstanceSettingsAsync(string instanceId, PluginInstanceSettingsUpdate update) =>
        _instanceOps.UpdateInstanceSettingsAsync(instanceId, update);
    internal Task<bool> UpdateInstanceSettingsInternalAsync(
        string instanceId,
        PluginInstanceSettingsUpdate update,
        bool allowAdvancedJvmArgs,
        Action<string>? onJvmArgsFiltered = null)
        => _instanceOps.UpdateInstanceSettingsAsync(instanceId, update, allowAdvancedJvmArgs, onJvmArgsFiltered);
    public Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled) =>
        _instanceOps.SetModEnabledAsync(instanceId, modFileName, enabled);
    public void OpenInstanceSettings(string instanceId, string? tab = null)
    {
        if (!string.IsNullOrWhiteSpace(instanceId))
            _openInstanceSettings?.Invoke(instanceId.Trim(), tab);
    }

    public Task<bool> LaunchInstanceAsync(string instanceId, PluginLaunchOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            throw new ArgumentException("Instance ID cannot be empty.", nameof(instanceId));
        return _launchInstance == null ? Task.FromResult(false) : _launchInstance(instanceId.Trim(), options);
    }

    public bool KillInstance(string instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) && _killInstance != null && _killInstance(instanceId.Trim());

    public void SetDiscordOverride(string? details, string? state) => SetDiscordOverrideInternal("host", details, state);
    public void ClearDiscordOverride() => ClearDiscordOverrideInternal("host");
    internal void SetDiscordOverrideInternal(string pluginId, string? details, string? state) =>
        DiscordPresenceService.SetPluginOverride(pluginId, details, state);
    internal void ClearDiscordOverrideInternal(string pluginId) => DiscordPresenceService.ClearPluginOverride(pluginId);

    internal string ResolveSafeInstanceFolderPath(string instanceId, string? subfolder) =>
        _instanceOps.ResolveSafeInstanceFolderPath(instanceId, subfolder);

    public async Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000)
    {
        if (string.IsNullOrWhiteSpace(host))
            return new PluginServerPingResult { Success = false, Error = "Host is empty." };

        var clampedPort = port is > 0 and < 65536 ? port : 25565;
        var clampedTimeout = Math.Clamp(timeoutMs, 500, 10000);
        var hostArg = host.Contains(':') ? host.Trim() : $"{host.Trim()}:{clampedPort}";
        var res = await MinecraftServerPinger.PingPublicAsync(
            hostArg,
            clampedTimeout,
            PluginHostHttpOperations.AllowLoopbackForTests).ConfigureAwait(false);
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

    public void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor) => _slotRegistry?.RegisterSidebarPage("host", descriptor);
    public void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor) => _slotRegistry?.RegisterHomeWidget("host", descriptor);
    public void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor) => _slotRegistry?.RegisterInstanceTab("host", descriptor);
    public void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor) => _slotRegistry?.RegisterInstanceAction("host", descriptor);
    public void RegisterOverlayControl(PluginOverlayDescriptor descriptor) => _slotRegistry?.RegisterOverlayControl("host", descriptor);
    public void UpdateSlotTitle(string slotId, string title) => _slotRegistry?.UpdateSlotTitle("host", slotId, title);
    public void UnregisterUiSlot(string slotId) => _slotRegistry?.UnregisterSlot("host", slotId);

    public static Uri ValidateHttpUrl(string url) => PluginHostHttpOperations.ValidateHttpUrl(url);
    internal static string SanitizePluginFolderName(string pluginId) => PluginHostFsOperations.SanitizePluginFolderName(pluginId);
}
