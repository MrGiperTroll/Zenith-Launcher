using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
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
        _scopedCatalogService = inner.ServiceRegistry.Wrap(inner.CatalogOperations.CreateScopedCatalogService(EnsurePermission, isFullTrust));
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

    public string HttpPostJson(string url, string jsonBody)
    {
        var uri = PluginHostHttpOperations.ValidateHttpUrl(url);
        EnsurePermission(PluginPermissions.Network, "http.postJson", $"POST {uri.Host}{uri.AbsolutePath}");
        return _inner.HttpPostJson(url, jsonBody);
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
        EnforcePathAccess(destPath, "http.download", isDirectoryContainerOp: false, logWhenAllowed: true);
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

    public void DeleteFile(string path)
    {
        EnforcePathAccess(path, "fs.deleteFile", isDirectoryContainerOp: false, logWhenAllowed: true);
        _inner.DeleteFile(path);
    }

    public void DeleteDirectory(string path, bool recursive = true)
    {
        EnforcePathAccess(path, "fs.deleteDir", isDirectoryContainerOp: true, logWhenAllowed: true);
        _inner.DeleteDirectory(path, recursive);
    }

    public void MovePath(string sourcePath, string destPath, bool overwrite = true)
    {
        bool srcIsDir = !string.IsNullOrWhiteSpace(sourcePath) && Directory.Exists(sourcePath);
        EnforcePathAccess(sourcePath, "fs.move", isDirectoryContainerOp: srcIsDir, logWhenAllowed: true);
        EnforcePathAccess(destPath, "fs.move", isDirectoryContainerOp: true, logWhenAllowed: true);
        _inner.MovePath(sourcePath, destPath, overwrite);
    }

    public void UnzipArchive(string zipPath, string destDir, bool overwrite = true)
    {
        EnforcePathAccess(zipPath, "fs.unzip", isDirectoryContainerOp: false, logWhenAllowed: true);
        EnforcePathAccess(destDir, "fs.unzip", isDirectoryContainerOp: true, logWhenAllowed: true);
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
        _recordAudit(_pluginId, "launch.start", instanceId, PluginAuditOutcome.Allowed);
        return _inner.LaunchInstanceAsync(instanceId, options);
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
        var resolvedOwnDataDir = ResolveLinkTargetIfPresent(ownDataDir) ?? ownDataDir;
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

    private bool IsWithinAnyInstanceDirectory(string fullPath)
    {
        var defaultInstancesDir = NormalizePath(Path.Combine(ZenithPaths.AppDataDir, "instances"));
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

        if (MatchesProtectedPath(fullPath, accountsPath, isDirectoryContainerOp) ||
            MatchesProtectedPath(fullPath, statePath, isDirectoryContainerOp))
        {
            return true;
        }

        var resolvedAccounts = ResolveLinkTargetIfPresent(accountsPath);
        if (resolvedAccounts != null && MatchesProtectedPath(fullPath, resolvedAccounts, isDirectoryContainerOp))
            return true;

        var resolvedState = ResolveLinkTargetIfPresent(statePath);
        if (resolvedState != null && MatchesProtectedPath(fullPath, resolvedState, isDirectoryContainerOp))
            return true;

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
        try
        {
            var currentPath = NormalizePath(fullPath);
            var resolvedAny = false;

            for (int hop = 0; hop < MaxHops; hop++)
            {
                var nextPath = ResolveDeepestLinkSegment(currentPath);
                if (nextPath == null)
                    break;

                resolvedAny = true;
                if (string.Equals(nextPath, currentPath, StringComparison.OrdinalIgnoreCase))
                    break;

                currentPath = nextPath;
            }

            return resolvedAny ? currentPath : null;
        }
        catch
        {
            // Fall back cleanly if link metadata cannot be inspected
            return null;
        }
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
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            if (!string.IsNullOrEmpty(info.LinkTarget))
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target != null)
                    return NormalizePath(target.FullName);
            }
        }
        else if (Directory.Exists(path))
        {
            var dir = new DirectoryInfo(path);
            if (!string.IsNullOrEmpty(dir.LinkTarget))
            {
                var target = dir.ResolveLinkTarget(returnFinalTarget: true);
                if (target != null)
                    return NormalizePath(target.FullName);
            }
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
