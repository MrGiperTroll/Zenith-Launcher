using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Microsoft.Win32.SafeHandles;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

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
    private readonly PluginLifecycleScope? _scope;
    private readonly bool _isFullTrust;
    private readonly IPluginModalService _scopedModalService;
    private readonly IPluginThemeService _scopedThemeService;
    private readonly IPluginUiPatchService _scopedPatchService;
    private readonly IPluginCatalogService _scopedCatalogService;
    private readonly IPluginJavaService _scopedJavaService;
    private readonly IPluginModAuditService _scopedModAuditService;
    private readonly PluginScopedServiceProvider _services;

    public PluginScopedHost(
        string pluginId,
        PluginHostBridge inner,
        Func<string, string, bool> hasPermission,
        Action<string, string, string, PluginAuditOutcome> recordAudit,
        PluginUiSlotRegistry? slotRegistry = null,
        bool isFullTrust = false,
        PluginLifecycleScope? scope = null,
        bool isBuiltInAiFullTrust = false)
    {
        _pluginId = pluginId;
        _inner = inner;
        _hasPermission = hasPermission;
        _recordAudit = recordAudit;
        _slotRegistry = slotRegistry;
        _scope = scope;
        _isFullTrust = isFullTrust;

        _scopedModalService = inner.ModalCoordinator.CreateScopedService(pluginId, scope);
        _scopedThemeService = inner.ServiceRegistry.Wrap(inner.ThemeService.CreateScopedService(pluginId, scope));
        _scopedPatchService = inner.VisualPatchService.CreateScopedService(pluginId, scope);
        _scopedCatalogService = inner.ServiceRegistry.Wrap(
            inner.CatalogOperations.CreateScopedCatalogService(EnsurePermission, isFullTrust, EnforceCatalogModFileAccess));
        _scopedJavaService = inner.CatalogOperations.CreateScopedJavaService(EnsurePermission, isFullTrust);
        _scopedModAuditService = inner.CatalogOperations.CreateScopedModAuditService(EnsurePermission, isFullTrust);
        _services = new PluginScopedServiceProvider(
            this,
            inner.ServiceRegistry,
            _scopedModalService,
            _scopedThemeService,
            _scopedPatchService,
            isFullTrust,
            _scopedCatalogService,
            _scopedJavaService,
            _scopedModAuditService,
            isBuiltInAiFullTrust,
            () => _inner.AiCrashDoctor);
    }

    public IServiceProvider Services => _services;
    public CancellationToken LifetimeToken => _scope?.LifetimeToken ?? CancellationToken.None;

    internal IPluginModalService ScopedModalService => _scopedModalService;
    internal IPluginThemeService ScopedThemeService => _scopedThemeService;
    internal IPluginUiPatchService ScopedPatchService => _scopedPatchService;
    internal IPluginCatalogService ScopedCatalogService => _scopedCatalogService;
    internal IPluginJavaService ScopedJavaService => _scopedJavaService;
    internal IPluginModAuditService ScopedModAuditService => _scopedModAuditService;
    internal PluginLifecycleScope? LifecycleScope => _scope;
    internal void RollbackFailedLoad(Action cleanup)
    {
        if (_scope is { ManagerOwned: true })
        {
            _scope.FailedLoadCleanup = cleanup;
            return;
        }
        try { Rollback(); }
        finally { cleanup(); }
    }

    internal void Rollback() => _scope?.ExecuteRollback(_inner.ModalCoordinator, _inner.VisualPatchService,
        _inner.ThemeService, _slotRegistry);
    internal bool IsFullTrust => _isFullTrust;
    internal bool HasPermission(string permission) => _isFullTrust || _hasPermission(_pluginId, permission);

    public string LauncherVersion => _inner.LauncherVersion;
    public string PluginsDirectory => _inner.PluginsDirectory;
    public string CurrentLanguage => _inner.CurrentLanguage;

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
    public void ShowToast(string message, string? tone) => _inner.ShowToast(message, tone);
    public void ShowDialog(string title, string message) => _inner.ShowDialog(title, message);
    public void CopyTextToClipboard(string text) => _inner.CopyTextToClipboard(text);
    public void LogInfo(string pluginId, string message) => _inner.LogInfo(_pluginId, message);
    public void LogWarn(string pluginId, string message) => _inner.LogWarn(_pluginId, message);
    public void LogError(string pluginId, string message) => _inner.LogError(_pluginId, message);

    public string HttpGetText(string url)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.get", $"GET {uri.Host}{uri.AbsolutePath}");
        return _inner.HttpGetText(url);
    }

    internal string HttpGetText(string url, CancellationToken ct)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.get", $"GET {uri.Host}{uri.AbsolutePath}");
        return PluginHostHttpOperations.HttpGetText(url, ct);
    }

    public string HttpPostJson(string url, string jsonBody)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.postJson", $"POST {uri.Host}{uri.AbsolutePath}");
        return _inner.HttpPostJson(url, jsonBody);
    }

    internal string HttpPostJson(string url, string jsonBody, CancellationToken ct)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.postJson", $"POST {uri.Host}{uri.AbsolutePath}");
        return PluginHostHttpOperations.HttpPostJson(url, jsonBody, ct);
    }

    public Task<PluginHttpResponse> SendHttpAsync(PluginHttpRequestOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var uri = PluginHostHttpOperations.ValidateHttpUrl(options.Url);
        var method = string.IsNullOrWhiteSpace(options.Method) ? "GET" : options.Method.Trim().ToUpperInvariant();
        EnsurePermission(PluginPermissions.Network, "http.request", $"{method} {uri.Host}{uri.AbsolutePath}");
        return _inner.SendHttpAsync(options, ct);
    }

    public Task DownloadFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.download", $"{uri.Host}{uri.AbsolutePath}");
        EnforcePathAccess(destPath, "http.download", isDirectoryContainerOp: false, logWhenAllowed: true, isWriteOrMutate: true);
        return _inner.DownloadFileAsync(url, destPath, ct);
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

    internal string ReadFileTextBounded(string path, int maxChars)
    {
        EnforcePathAccess(path, "fs.readText", isDirectoryContainerOp: false, logWhenAllowed: true);
        return PluginHostFsOperations.ReadFileTextBounded(path, maxChars);
    }

    internal string ReadFileTextCapped(string path, int maxChars)
    {
        EnforcePathAccess(path, "fs.readText", isDirectoryContainerOp: false, logWhenAllowed: true);
        return PluginHostFsOperations.ReadFileTextCapped(path, maxChars);
    }

    public void WriteFileText(string path, string content)
    {
        EnforcePathAccess(path, "fs.writeText", isDirectoryContainerOp: false, logWhenAllowed: true, isWriteOrMutate: true);
        _inner.WriteFileText(path, content);
    }

    public void CreateDirectory(string path)
    {
        EnforcePathAccess(path, "fs.createDir", isDirectoryContainerOp: false, logWhenAllowed: false, isWriteOrMutate: true);
        _inner.CreateDirectory(path);
    }

    public void CopyDirectory(string sourceDir, string targetDir, bool overwrite = true)
    {
        EnforcePathAccess(sourceDir, "fs.copyDir", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: false);
        EnforcePathAccess(targetDir, "fs.copyDir", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: true);
        if (!_isFullTrust)
            EnforceNoProtectedPluginArtifactsInSource(sourceDir, targetDir, "fs.copyDir");
        _inner.CopyDirectory(sourceDir, targetDir, overwrite);
    }

    public void ZipDirectory(string sourceDir, string zipFilePath)
    {
        EnforcePathAccess(sourceDir, "fs.zipDir", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: false);
        EnforcePathAccess(zipFilePath, "fs.zipDir", isDirectoryContainerOp: false, logWhenAllowed: true, isWriteOrMutate: true);
        _inner.ZipDirectory(sourceDir, zipFilePath);
    }

    public void DeleteFile(string path)
    {
        EnforcePathAccess(path, "fs.deleteFile", isDirectoryContainerOp: false, logWhenAllowed: true, isWriteOrMutate: true);
        _inner.DeleteFile(path);
    }

    public void DeleteDirectory(string path, bool recursive = true)
    {
        EnforcePathAccess(path, "fs.deleteDir", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: true);
        _inner.DeleteDirectory(path, recursive);
    }

    public void MovePath(string sourcePath, string destPath, bool overwrite = true)
    {
        bool srcIsDir = !string.IsNullOrWhiteSpace(sourcePath) && Directory.Exists(sourcePath);
        EnforcePathAccess(sourcePath, "fs.move", isDirectoryContainerOp: srcIsDir, logWhenAllowed: true, isWriteOrMutate: true);
        EnforcePathAccess(destPath, "fs.move", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: true);
        if (!_isFullTrust)
            EnforceNoProtectedPluginArtifactsInSource(sourcePath, destPath, "fs.move", forbidReplacingOwnDataDir: srcIsDir);
        _inner.MovePath(sourcePath, destPath, overwrite);
    }

    private void EnforceNoProtectedPluginArtifactsInSource(string sourcePath, string destPath, string action, bool forbidReplacingOwnDataDir = false)
    {
        var fullDest = NormalizePath(destPath);
        var resolvedDest = ResolveLinkTargetIfPresent(fullDest) ?? fullDest;
        var pluginsRoot = NormalizePath(ZenithPaths.PluginsDir);
        var resolvedPluginsRoot = ResolveLinkTargetIfPresent(pluginsRoot) ?? pluginsRoot;
        bool targetsPlugins = IsPathWithin(fullDest, pluginsRoot) || IsPathWithin(resolvedDest, resolvedPluginsRoot);
        if (!targetsPlugins)
            return;

        var ownDataDir = NormalizePath(_inner.GetPluginDataDir(_pluginId));
        var resolvedOwnDataDir = ResolveLinkTargetIfPresent(ownDataDir) ?? ownDataDir;
        if (forbidReplacingOwnDataDir &&
            (string.Equals(fullDest, ownDataDir, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(resolvedDest, resolvedOwnDataDir, StringComparison.OrdinalIgnoreCase)))
        {
            _recordAudit(_pluginId, action, "Blocked replacing own plugin data directory", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException("Replacing the plugin data directory itself is forbidden.");
        }

        var fullSource = NormalizePath(sourcePath);
        if (File.Exists(fullSource))
        {
            var srcName = Path.GetFileName(fullSource);
            if (string.Equals(srcName, "PLUGINS_AI_GUIDE.md", StringComparison.OrdinalIgnoreCase) || IsProtectedPluginArtifactName(srcName))
            {
                _recordAudit(_pluginId, action, $"Blocked moving/copying protected artifact '{srcName}' into plugins/", PluginAuditOutcome.Denied);
                throw new UnauthorizedAccessException($"Moving or copying protected plugin artifact '{srcName}' into plugins/ is forbidden.");
            }
            return;
        }

        if (Directory.Exists(fullSource) && DirectoryContainsAnyProtectedArtifactRecursive(fullSource))
        {
            _recordAudit(_pluginId, action, "Blocked moving/copying protected plugin artifact into plugins/", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException("Moving or copying protected plugin artifacts into plugins/ is forbidden.");
        }
    }

    public void UnzipArchive(string zipPath, string destDir, bool overwrite = true)
    {
        EnforcePathAccess(zipPath, "fs.unzip", isDirectoryContainerOp: false, logWhenAllowed: true, isWriteOrMutate: false);
        EnforcePathAccess(destDir, "fs.unzip", isDirectoryContainerOp: true, logWhenAllowed: true, isWriteOrMutate: true);
        if (!_isFullTrust)
            ValidateZipEntriesForDestination(zipPath, destDir);
        _inner.UnzipArchive(zipPath, destDir, overwrite);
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

    public bool OpenInstanceFile(string instanceId, string relativePath)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.FsInstances, "instances.openFile", $"Open file '{instanceId}':{relativePath}");

        return _inner.OpenInstanceFile(instanceId, relativePath);
    }

    public IReadOnlyList<PluginModInfo> GetInstanceMods(string instanceId)
        => _inner.GetInstanceMods(instanceId);

    public PluginInstanceSettingsInfo? GetInstanceSettings(string instanceId)
        => _inner.GetInstanceSettings(instanceId);

    public Task<bool> UpdateInstanceSettingsAsync(string instanceId, PluginInstanceSettingsUpdate update)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.FsInstances, "instances.updateSettings", instanceId);

        bool allowAdvancedJvmArgs = _isFullTrust || _hasPermission(_pluginId, PluginPermissions.JvmAdvanced);
        if (!allowAdvancedJvmArgs && (update.JavaMode != null || update.CustomJavaPath != null))
        {
            _recordAudit(
                _pluginId,
                "instances.updateSettings",
                $"{instanceId} (JavaMode/CustomJavaPath requires {PluginPermissions.JvmAdvanced})",
                PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException(
                $"Plugin '{_pluginId}' requires '{PluginPermissions.JvmAdvanced}' to modify JavaMode or CustomJavaPath.");
        }

        return _inner.UpdateInstanceSettingsInternalAsync(
            instanceId,
            update,
            allowAdvancedJvmArgs,
            msg => _recordAudit(_pluginId, "jvm.filter", msg, PluginAuditOutcome.Filtered));
    }

    public Task<bool> SetModEnabledAsync(string instanceId, string modFileName, bool enabled)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.FsInstances, "instances.setModEnabled", $"{instanceId}:{modFileName}->{enabled}");

        return _inner.SetModEnabledAsync(instanceId, modFileName, enabled);
    }

    public void OpenInstanceSettings(string instanceId, string? tab = null)
    {
        _recordAudit(_pluginId, "instances.openSettings", $"{instanceId}:{tab ?? "Settings"}", PluginAuditOutcome.Allowed);
        _inner.OpenInstanceSettings(instanceId, tab);
    }

    public Task<bool> LaunchInstanceAsync(string instanceId, PluginLaunchOptions? options = null)
    {
        var effectiveOptions = SanitizeLaunchOptions(options);
        _recordAudit(_pluginId, "launch.start", instanceId, PluginAuditOutcome.Allowed);
        return _inner.LaunchInstanceAsync(instanceId, effectiveOptions);
    }

    private PluginLaunchOptions? SanitizeLaunchOptions(PluginLaunchOptions? options)
    {
        if (options == null)
            return null;

        bool allowAdvanced = _isFullTrust || _hasPermission(_pluginId, PluginPermissions.JvmAdvanced);
        string? quickPlay = options.QuickPlayServer;
        if (!string.IsNullOrWhiteSpace(quickPlay))
        {
            var trimmedQp = quickPlay.Trim();
            if (PluginManager.HasControlChars(trimmedQp) ||
                trimmedQp.StartsWith('-') ||
                trimmedQp.IndexOfAny([' ', '\t', '"', '\'']) >= 0)
            {
                _recordAudit(_pluginId, "launch.quickPlay", $"Blocked invalid QuickPlayServer '{trimmedQp}'", PluginAuditOutcome.Denied);
                throw new UnauthorizedAccessException("QuickPlayServer contains forbidden flag prefix, whitespace, quotes, or control characters.");
            }
            quickPlay = trimmedQp;
        }

        List<string> safeGameArgs = new();
        if (options.ExtraGameArgs is { Count: > 0 })
        {
            foreach (var rawArg in options.ExtraGameArgs)
            {
                if (rawArg != null && PluginManager.HasControlChars(rawArg))
                {
                    _recordAudit(_pluginId, "gamearg.filter", "Blocked game argument containing control characters", PluginAuditOutcome.Denied);
                    throw new UnauthorizedAccessException("ExtraGameArgs must not contain control characters.");
                }
            }

            safeGameArgs = PluginManager.FilterGameArgs(
                options.ExtraGameArgs,
                allowAdvanced,
                onAllowed: arg => _recordAudit(_pluginId, "gamearg.advanced", $"Added '{arg}'", PluginAuditOutcome.Allowed),
                onFiltered: msg => _recordAudit(_pluginId, "gamearg.filter", msg, PluginAuditOutcome.Filtered));
        }

        return new PluginLaunchOptions
        {
            QuickPlayServer = quickPlay,
            ExtraGameArgs = safeGameArgs
        };
    }

    public bool KillInstance(string instanceId)
    {
        _recordAudit(_pluginId, "launch.kill", instanceId, PluginAuditOutcome.Allowed);
        return _inner.KillInstance(instanceId);
    }

    public Task<PluginServerPingResult> PingMinecraftServerAsync(string host, int port = 25565, int timeoutMs = 4000)
    {
        if (!_isFullTrust)
            EnsurePermission(PluginPermissions.Network, "minecraft.pingServer", $"{host}:{port}");

        return _inner.PingMinecraftServerAsync(host, port, timeoutMs);
    }

    public void SetDiscordOverride(string? details, string? state)
    {
        _recordAudit(_pluginId, "discord.setOverride", $"{details ?? ""} | {state ?? ""}", PluginAuditOutcome.Allowed);
        _inner.SetDiscordOverrideInternal(_pluginId, details, state);
    }

    public void ClearDiscordOverride()
    {
        _recordAudit(_pluginId, "discord.clearOverride", _pluginId, PluginAuditOutcome.Allowed);
        _inner.ClearDiscordOverrideInternal(_pluginId);
    }

    // Check the lifetime when the UI dispatcher actually runs the request. The old
    // generation may already have been replaced by a plugin with the same id.
    private void ChangeSlots(Action<PluginUiSlotRegistry> change)
    {
        if (_slotRegistry == null || _scope?.IsRolledBack == true) return;
        PluginUiDispatch.Run(() =>
        {
            if (_scope?.IsRolledBack != true) change(_slotRegistry);
        });
    }

    public void RegisterSidebarPage(PluginSidebarPageDescriptor descriptor)
        => ChangeSlots(slots => slots.RegisterSidebarPage(_pluginId, descriptor));

    public void RegisterHomeWidget(PluginHomeWidgetDescriptor descriptor)
        => ChangeSlots(slots => slots.RegisterHomeWidget(_pluginId, descriptor));

    public void RegisterInstanceTab(PluginInstanceTabDescriptor descriptor)
        => ChangeSlots(slots => slots.RegisterInstanceTab(_pluginId, descriptor));

    public void RegisterInstanceAction(PluginInstanceActionDescriptor descriptor)
        => ChangeSlots(slots => slots.RegisterInstanceAction(_pluginId, descriptor));

    public void RegisterOverlayControl(PluginOverlayDescriptor descriptor)
    {
        if (!_isFullTrust)
        {
            _recordAudit(_pluginId, "ui.overlay", $"Denied overlay '{descriptor.Id}' (managed .dll only)", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException("Overlay UI controls are only supported for managed .NET (.dll) plugins.");
        }

        ChangeSlots(slots => slots.RegisterOverlayControl(_pluginId, descriptor));
    }

    public void UpdateSlotTitle(string slotId, string title)
        => ChangeSlots(slots => slots.UpdateSlotTitle(_pluginId, slotId, title));

    public void UnregisterUiSlot(string slotId)
        => ChangeSlots(slots => slots.UnregisterSlot(_pluginId, slotId));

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

    private static readonly string[] ProtectedPluginArtifactSuffixes =
    [
        ".dll",
        ".deps.json",
        ".runtimeconfig.json",
        ".plugin.json",
        ".js",
        ".mjs",
        ".cjs",
        ".pdb",
        ".exe",
        ".so",
        ".dylib"
    ];

    private void EnforceCatalogModFileAccess(string rawPath, string action)
    {
        if (_isFullTrust)
            return;

        EnforcePathAccess(rawPath, action, isDirectoryContainerOp: false, logWhenAllowed: false, isWriteOrMutate: false);

        var fullPath = NormalizePath(rawPath);
        var resolvedTarget = ResolveLinkTargetIfPresent(fullPath);
        var effectivePath = resolvedTarget ?? fullPath;

        if (!IsJarOrDisabledJar(fullPath) || !IsJarOrDisabledJar(effectivePath))
        {
            _recordAudit(_pluginId, action, $"Blocked non-jar target '{Path.GetFileName(fullPath)}'", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException($"Catalog operations only accept .jar or .jar.disabled files: '{fullPath}'.");
        }

        var ownDataDir = NormalizePath(_inner.GetPluginDataDir(_pluginId));
        var resolvedOwnDataDir = ResolveLinkTargetIfPresent(ownDataDir) ?? ownDataDir;
        bool inOwnData = IsPathWithin(fullPath, ownDataDir) &&
                         (resolvedTarget == null || IsPathWithin(resolvedTarget, ownDataDir) || IsPathWithin(resolvedTarget, resolvedOwnDataDir));
        bool inInstance = IsWithinAnyInstanceDirectory(fullPath) &&
                          (resolvedTarget == null || IsWithinAnyInstanceDirectory(resolvedTarget));

        if (!inOwnData && !inInstance)
        {
            _recordAudit(_pluginId, action, $"Blocked catalog path outside instances/dataDir '{Path.GetFileName(fullPath)}'", PluginAuditOutcome.Denied);
            throw new UnauthorizedAccessException($"Plugin '{_pluginId}' may only inspect mod archives within instance directories or its own data directory.");
        }
    }

    private void EnforcePathAccess(
        string rawPath,
        string action,
        bool isDirectoryContainerOp,
        bool logWhenAllowed,
        bool isWriteOrMutate = false)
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
        var resolvedOwnDataDir = ResolveLinkTargetIfPresent(ownDataDir) ?? ownDataDir;

        if (isWriteOrMutate)
        {
            EnforcePluginsDirWriteProtection(fullPath, resolvedTarget, ownDataDir, resolvedOwnDataDir, isDirectoryContainerOp, action);
        }

        if (IsPathWithin(fullPath, ownDataDir) &&
            (resolvedTarget == null || IsPathWithin(resolvedTarget, ownDataDir) || IsPathWithin(resolvedTarget, resolvedOwnDataDir)))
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

    private void EnforcePluginsDirWriteProtection(
        string fullPath,
        string? resolvedTarget,
        string ownDataDir,
        string resolvedOwnDataDir,
        bool isDirectoryContainerOp,
        string action)
    {
        var pluginsRoot = NormalizePath(ZenithPaths.PluginsDir);
        var resolvedPluginsRoot = ResolveLinkTargetIfPresent(pluginsRoot) ?? pluginsRoot;

        bool CheckSingle(string candidate)
        {
            bool withinPlugins = IsPathWithin(candidate, pluginsRoot) || IsPathWithin(candidate, resolvedPluginsRoot);
            if (!withinPlugins)
            {
                if (isDirectoryContainerOp && (IsPathWithin(pluginsRoot, candidate) || IsPathWithin(resolvedPluginsRoot, candidate)))
                    return false;
                return true;
            }

            // Never allow mutating the plugins root directory itself or PLUGINS_AI_GUIDE.md.
            if (string.Equals(candidate, pluginsRoot, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate, resolvedPluginsRoot, StringComparison.OrdinalIgnoreCase))
                return false;

            var fileName = Path.GetFileName(candidate);
            if (string.Equals(fileName, "PLUGINS_AI_GUIDE.md", StringComparison.OrdinalIgnoreCase))
                return false;

            if (IsProtectedPluginArtifactName(fileName))
                return false;

            bool withinOwn = IsPathWithin(candidate, ownDataDir) || IsPathWithin(candidate, resolvedOwnDataDir);
            if (!withinOwn)
                return false;

            if (DirectoryContainsManagedPluginArtifact(ownDataDir) ||
                (!string.Equals(ownDataDir, resolvedOwnDataDir, StringComparison.OrdinalIgnoreCase) &&
                 DirectoryContainsManagedPluginArtifact(resolvedOwnDataDir)))
                return false;

            if (isDirectoryContainerOp && Directory.Exists(candidate) && DirectoryContainsAnyProtectedArtifactRecursive(candidate))
                return false;

            return true;
        }

        if (!CheckSingle(fullPath) || (resolvedTarget != null && !CheckSingle(resolvedTarget)))
        {
            _recordAudit(_pluginId, action, $"Blocked plugin artifact mutation '{Path.GetFileName(fullPath)}'", PluginAuditOutcome.Denied);
            LauncherLog.Warn($"[Plugin:{_pluginId}] Security block on plugin directory mutation '{fullPath}' ({action}).");
            throw new UnauthorizedAccessException($"Mutating plugin code, sidecars, or sibling plugin folders is forbidden: '{fullPath}'.");
        }
    }

    private void ValidateZipEntriesForDestination(string zipPath, string destDir)
    {
        var fullDest = NormalizePath(destDir);
        var resolvedDest = ResolveLinkTargetIfPresent(fullDest) ?? fullDest;
        var pluginsRoot = NormalizePath(ZenithPaths.PluginsDir);
        var resolvedPluginsRoot = ResolveLinkTargetIfPresent(pluginsRoot) ?? pluginsRoot;
        bool targetsPluginsDir = IsPathWithin(fullDest, pluginsRoot) || IsPathWithin(resolvedDest, resolvedPluginsRoot);
        if (!targetsPluginsDir)
            return;

        using var archive = ZipFile.OpenRead(NormalizePath(zipPath));
        foreach (var entry in archive.Entries)
        {
            var entryName = (entry.FullName ?? string.Empty).Replace('\\', '/');
            if (entryName.Contains("..", StringComparison.Ordinal) ||
                entryName.StartsWith('/') ||
                entryName.Contains(':'))
            {
                _recordAudit(_pluginId, "fs.unzip", $"Blocked unsafe zip entry '{entryName}'", PluginAuditOutcome.Denied);
                throw new UnauthorizedAccessException($"Archive contains unsafe entry path '{entryName}'.");
            }

            var leaf = Path.GetFileName(entryName.TrimEnd('/'));
            if (!string.IsNullOrEmpty(leaf) &&
                (IsProtectedPluginArtifactName(leaf) || string.Equals(leaf, "PLUGINS_AI_GUIDE.md", StringComparison.OrdinalIgnoreCase)))
            {
                _recordAudit(_pluginId, "fs.unzip", $"Blocked protected artifact in archive '{entryName}'", PluginAuditOutcome.Denied);
                throw new UnauthorizedAccessException($"Extracting executable or plugin artifact '{entryName}' into plugins directory is forbidden.");
            }
        }
    }

    private static bool IsJarOrDisabledJar(string path)
    {
        var name = Path.GetFileName(path);
        return !string.IsNullOrEmpty(name) &&
               (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsProtectedPluginArtifactName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        foreach (var suffix in ProtectedPluginArtifactSuffixes)
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool DirectoryContainsManagedPluginArtifact(string dirPath)
    {
        try
        {
            if (!Directory.Exists(dirPath))
                return false;
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.TopDirectoryOnly))
            {
                if (IsProtectedPluginArtifactName(Path.GetFileName(file)))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // Fail closed if plugin folder cannot be inspected
        }

        return false;
    }

    private static bool DirectoryContainsAnyProtectedArtifactRecursive(string dirPath)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                if (IsProtectedPluginArtifactName(Path.GetFileName(file)))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        return false;
    }

    private bool IsWithinAnyInstanceDirectory(string fullPath)
    {
        var defaultInstancesDir = NormalizePath(ZenithPaths.InstancesDir);
        if (IsPathWithinOrResolvedRoot(fullPath, defaultInstancesDir))
            return true;

        foreach (var inst in _inner.GetInstances())
        {
            if (string.IsNullOrWhiteSpace(inst.Path))
                continue;

            var instRoot = NormalizePath(inst.Path);
            if (IsPathWithinOrResolvedRoot(fullPath, instRoot))
                return true;
        }

        return false;
    }

    private static bool IsPathWithinOrResolvedRoot(string candidate, string root)
    {
        if (IsPathWithin(candidate, root))
            return true;

        var resolvedRoot = ResolveLinkTargetIfPresent(root);
        return resolvedRoot != null && IsPathWithin(candidate, resolvedRoot);
    }

    private static bool IsProtectedSecretTarget(string fullPath, bool isDirectoryContainerOp)
    {
        var accountsPath = NormalizePath(ZenithPaths.AccountsFilePath);
        var statePath = NormalizePath(ZenithPaths.PluginsStateFilePath);
        var configPath = NormalizePath(ZenithPaths.ConfigFilePath);
        var defaultAppDataDir = NormalizePath(ZenithPaths.DefaultAppDataDir);
        var dataRootPointerPath = NormalizePath(Path.Combine(ZenithPaths.DefaultAppDataDir, "data_root.txt"));
        var appDataDir = NormalizePath(ZenithPaths.AppDataDir);

        var protectedFiles = new List<string>(8)
        {
            accountsPath,
            statePath,
            configPath,
            dataRootPointerPath
        };

        var stateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { appDataDir };
        var rawStateDir = Path.GetDirectoryName(statePath);
        if (!string.IsNullOrWhiteSpace(rawStateDir))
            stateDirs.Add(NormalizePath(rawStateDir));

        foreach (var path in protectedFiles.ToArray())
        {
            var resolved = ResolveLinkTargetIfPresent(path);
            if (resolved != null)
                protectedFiles.Add(resolved);
        }

        var resolvedState = ResolveLinkTargetIfPresent(statePath);
        var resolvedStateDir = resolvedState != null ? Path.GetDirectoryName(resolvedState) : null;
        if (!string.IsNullOrWhiteSpace(resolvedStateDir))
            stateDirs.Add(NormalizePath(resolvedStateDir));

        var resolvedDefaultAppData = ResolveLinkTargetIfPresent(defaultAppDataDir);
        if (resolvedDefaultAppData != null)
            protectedFiles.Add(NormalizePath(Path.Combine(resolvedDefaultAppData, "data_root.txt")));

        foreach (var protectedFile in protectedFiles)
        {
            if (MatchesProtectedPath(fullPath, protectedFile, isDirectoryContainerOp) ||
                (fullPath.StartsWith(protectedFile + ".", StringComparison.OrdinalIgnoreCase) &&
                 fullPath.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(Path.GetDirectoryName(fullPath), Path.GetDirectoryName(protectedFile), StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        if (isDirectoryContainerOp)
        {
            foreach (var dir in stateDirs)
            {
                if (IsPathWithin(dir, fullPath))
                    return true;
            }
            if (IsPathWithin(defaultAppDataDir, fullPath) ||
                (resolvedDefaultAppData != null && IsPathWithin(resolvedDefaultAppData, fullPath)))
                return true;
        }

        var candidateDirRaw = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(candidateDirRaw))
        {
            var candidateDir = NormalizePath(candidateDirRaw);
            var candidateName = Path.GetFileName(fullPath);
            if (candidateName.StartsWith("plugins_state.json", StringComparison.OrdinalIgnoreCase) &&
                candidateName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) &&
                stateDirs.Contains(candidateDir))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesProtectedPath(string candidate, string protectedPath, bool isDirectoryContainerOp)
    {
        if (string.Equals(candidate, protectedPath, StringComparison.OrdinalIgnoreCase))
            return true;

        // Prevent copying/zipping a parent folder (e.g. AppDataDir) that directly contains protected files
        return isDirectoryContainerOp && IsPathWithin(protectedPath, candidate);
    }

    internal static string? ResolveLinkTargetIfPresent(string fullPath)
    {
        const int MaxHops = 8;
        var currentPath = NormalizePath(fullPath);
        var resolvedAny = false;

        int hop = 0;
        for (; hop < MaxHops; hop++)
        {
            var nextPath = ResolveDeepestLinkSegment(currentPath);
            if (nextPath == null)
                break;

            resolvedAny = true;
            if (string.Equals(nextPath, currentPath, StringComparison.OrdinalIgnoreCase))
                break;

            currentPath = nextPath;
        }

        if (hop == MaxHops && ResolveDeepestLinkSegment(currentPath) != null)
            throw new UnauthorizedAccessException($"Symbolic link resolution exceeded maximum depth ({MaxHops}) for '{fullPath}'.");

        if (OperatingSystem.IsWindows())
        {
            var finalPath = ResolveFinalPathNameWindowsIfExists(currentPath);
            if (finalPath != null && !string.Equals(finalPath, currentPath, StringComparison.OrdinalIgnoreCase))
            {
                currentPath = finalPath;
                resolvedAny = true;
            }
        }

        return resolvedAny ? currentPath : null;
    }

    private static string? ResolveDeepestLinkSegment(string normalizedPath)
    {
        var suffixSegments = new List<string>();
        var probe = normalizedPath;

        while (!string.IsNullOrEmpty(probe))
        {
            string? resolvedBase = TryResolveSingleLinkTarget(probe);
            if (resolvedBase != null)
            {
                if (suffixSegments.Count == 0)
                    return resolvedBase;

                suffixSegments.Reverse();
                var combined = resolvedBase;
                foreach (var seg in suffixSegments)
                    combined = Path.Combine(combined, seg);
                return NormalizePath(combined);
            }

            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase))
                break;

            var leaf = Path.GetFileName(probe);
            if (!string.IsNullOrEmpty(leaf))
                suffixSegments.Add(leaf);

            probe = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (probe.EndsWith(':'))
                probe += Path.DirectorySeparatorChar;
        }

        return null;
    }

    private static string? TryResolveSingleLinkTarget(string path)
    {
        try
        {
            FileAttributes attrs;
            try { attrs = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                FileSystemInfo info = (attrs & FileAttributes.Directory) != 0
                    ? new DirectoryInfo(path)
                    : new FileInfo(path);
                if (!string.IsNullOrEmpty(info.LinkTarget))
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: false);
                    if (target != null)
                        return NormalizePath(target.FullName);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (IOException ex)
        {
            throw new UnauthorizedAccessException($"Failed to resolve link metadata for '{path}': {ex.Message}", ex);
        }

        return null;
    }

    private static string? ResolveFinalPathNameWindowsIfExists(string normalizedPath)
    {
        var suffixSegments = new List<string>();
        var probe = normalizedPath;

        while (!string.IsNullOrEmpty(probe))
        {
            if (File.Exists(probe) || Directory.Exists(probe))
            {
                var resolvedBase = TryGetFinalPathNameByHandle(probe);
                if (resolvedBase == null)
                    return null;

                var cleanBase = StripExtendedPrefixes(resolvedBase);
                if (suffixSegments.Count == 0)
                    return Path.GetFullPath(cleanBase).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                suffixSegments.Reverse();
                var combined = cleanBase;
                foreach (var seg in suffixSegments)
                    combined = Path.Combine(combined, seg);
                return Path.GetFullPath(combined).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase))
                break;

            var leaf = Path.GetFileName(probe);
            if (!string.IsNullOrEmpty(leaf))
                suffixSegments.Add(leaf);

            probe = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (probe.EndsWith(':'))
                probe += Path.DirectorySeparatorChar;
        }

        return null;
    }

    private static string? TryGetFinalPathNameByHandle(string path)
    {
        const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
        const uint OpenExisting = 3;
        const uint FileFlagBackupSemantics = 0x02000000;

        using var handle = CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        var buf = new char[512];
        uint len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
        if (len == 0)
            return null;

        if (len >= buf.Length)
        {
            buf = new char[len + 1];
            len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
            if (len == 0 || len >= buf.Length)
                return null;
        }

        return new string(buf, 0, (int)len);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be empty.", nameof(path));

        if (path.IndexOf('\0') >= 0)
            throw new UnauthorizedAccessException("Path contains null characters.");

        var raw = path.Trim();
        var slashNormalized = raw.Replace('/', '\\');

        if (OperatingSystem.IsWindows())
        {
            if (slashNormalized.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"Raw device paths are forbidden: '{path}'.");

            var stripped = StripExtendedPrefixes(slashNormalized);
            if (stripped.StartsWith(@"\\?\", StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"Unsupported extended device path: '{path}'.");

            ValidateNoAlternateDataStreamsOrTrailingDots(stripped, path);
            return Path.GetFullPath(stripped).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        if (raw.Contains("::", StringComparison.Ordinal) || raw.EndsWith("$DATA", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"Alternate Data Stream syntax is forbidden: '{path}'.");

        return Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string StripExtendedPrefixes(string slashNormalized)
    {
        var current = slashNormalized;
        for (int i = 0; i < 4; i++)
        {
            if (current.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                current = @"\\" + current[@"\\?\UNC\".Length..];
                continue;
            }

            if (current.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                var rest = current[@"\\?\".Length..];
                if (rest.Length >= 3 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && rest[2] == '\\')
                {
                    current = rest;
                    continue;
                }
                throw new UnauthorizedAccessException($"Unsupported extended device path: '{current}'.");
            }

            break;
        }

        return current;
    }

    private static void ValidateNoAlternateDataStreamsOrTrailingDots(string path, string original)
    {
        int checkStart = 0;
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            checkStart = 2;
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var thirdSlash = path.IndexOf('\\', 2);
            if (thirdSlash < 0)
                throw new UnauthorizedAccessException($"Invalid UNC path: '{original}'.");
            var fourthSlash = path.IndexOf('\\', thirdSlash + 1);
            checkStart = fourthSlash >= 0 ? fourthSlash + 1 : path.Length;
        }

        if (checkStart < path.Length && path.IndexOf(':', checkStart) >= 0)
            throw new UnauthorizedAccessException($"Alternate Data Streams and colons are forbidden: '{original}'.");

        if (checkStart >= path.Length)
            return;

        var remainder = path[checkStart..];
        foreach (var segment in remainder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
                continue;
            if (segment.EndsWith('.') || segment.EndsWith(' '))
                throw new UnauthorizedAccessException($"Path segments with trailing dots or spaces are forbidden: '{original}'.");
        }
    }

    private static bool IsPathWithin(string candidate, string root)
    {
        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
