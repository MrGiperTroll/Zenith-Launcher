using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Central coordinator for plugin discovery (.js and .dll), capability &amp; trust verification,
/// runtime audit log, lifecycle hooks, settings persistence, and UI synchronization.
/// </summary>
public sealed partial class PluginManager : ObservableObject, IDisposable
{
    private static readonly string[] AdvancedJvmPrefixes =
    [
        "-javaagent",
        "-agentlib",
        "-agentpath",
        "-xx:onerror",
        "-xx:onoutofmemoryerror",
        "-xbootclasspath"
    ];

    private static readonly string[] SensitiveEnvVars =
    [
        "JAVA_TOOL_OPTIONS",
        "_JAVA_OPTIONS",
        "JDK_JAVA_OPTIONS",
        "LD_PRELOAD",
        "DYLD_INSERT_LIBRARIES"
    ];

    private readonly IReadOnlyList<IPluginRuntime> _runtimes;
    private readonly PluginUiSlotRegistry _slotRegistry;
    private readonly object _stateLock = new();
    private readonly object _auditLock = new();
    private readonly Dictionary<string, IPluginInstance> _loadedInstances = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PluginAuditEntry>> _auditLogs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _launchTimestamps = new(StringComparer.OrdinalIgnoreCase);

    private IPluginHost? _host;
    private PluginsStateStore _stateStore = new();
    private bool _eventsHooked;
    private bool _isDisposed;

    public PluginManager(IReadOnlyList<IPluginRuntime>? runtimes = null)
    {
        _runtimes = runtimes ?? new IPluginRuntime[]
        {
            new JsPluginRuntime(),
            new DotNetPluginRuntime()
        };
        _slotRegistry = new PluginUiSlotRegistry(RecordPluginRuntimeError);
        _slotRegistry.SlotsChanged += OnSlotRegistryChanged;
        ExecuteProfileActionCommand = new RelayCommand<object?>(OnExecuteProfileActionCommand);
    }

    public ObservableCollection<PluginEntryViewModel> Plugins { get; } = new();
    public ObservableCollection<PluginProfileMenuItem> ProfileMenuItems { get; } = new();
    public ObservableCollection<PluginSidebarPageItem> SidebarPages => _slotRegistry.SidebarPages;
    public ObservableCollection<PluginHomeWidgetItem> TopHomeWidgets => _slotRegistry.TopHomeWidgets;
    public ObservableCollection<PluginHomeWidgetItem> BottomHomeWidgets => _slotRegistry.BottomHomeWidgets;
    public ObservableCollection<PluginOverlayItem> Overlays => _slotRegistry.Overlays;

    public bool HasPlugins => Plugins.Count > 0;
    public bool HasProfileMenuItems => ProfileMenuItems.Count > 0;
    public bool HasSidebarPages => SidebarPages.Count > 0;
    public bool HasTopHomeWidgets => TopHomeWidgets.Count > 0;
    public bool HasBottomHomeWidgets => BottomHomeWidgets.Count > 0;
    public bool HasOverlays => Overlays.Count > 0;
    public int LoadedPluginsCount => _loadedInstances.Count;

    public IRelayCommand<object?> ExecuteProfileActionCommand { get; }

    public Func<PluginTrustRequest, Task<bool>>? TrustConfirmationHandler { get; set; }
    public Func<InstanceModel?>? ResolveFallbackContextInstance { get; set; }
    public event Action? PluginFilterStateInvalidated;
    public event Action? UiSlotsChanged;

    public void Initialize(IPluginHost host, bool seedBundledPlugins = false)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        if (host is PluginHostBridge bridge)
            bridge.AttachSlotRegistry(_slotRegistry);

        if (!_eventsHooked)
        {
            _eventsHooked = true;
            ZenithTheme.ThemeApplied += OnHostThemeApplied;
            L10n.LanguageChanged += OnHostLanguageChanged;
        }

        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        SyncPluginsGuideFile();
        if (seedBundledPlugins)
            SeedBundledPlugins();
        ReloadPlugins();
        StartPluginsWatcher();
    }

    public IReadOnlyList<PluginInstanceTabItem> GetInstanceTabs() =>
        _slotRegistry.BuildInstanceTabs();

    public IReadOnlyList<PluginInstanceActionItem> GetInstanceActions(
        InstanceModel instance,
        InstanceActionPlacement placement) =>
        _slotRegistry.BuildInstanceActions(PluginInstanceMapper.FromModel(instance), placement);

    private void OnSlotRegistryChanged()
    {
        NotifySlotCollections();
        UiSlotsChanged?.Invoke();
    }

    private void NotifySlotCollections()
    {
        OnPropertyChanged(nameof(HasSidebarPages));
        OnPropertyChanged(nameof(HasTopHomeWidgets));
        OnPropertyChanged(nameof(HasBottomHomeWidgets));
        OnPropertyChanged(nameof(HasOverlays));
    }

    private void OnHostThemeApplied(string accentHex)
        => _ = InvokeThemeChangedAsync(accentHex);

    private void OnHostLanguageChanged()
    {
        PluginUiDispatch.Run(() =>
        {
            foreach (var entry in Plugins)
                entry.RefreshSettingsUiState();
        });
        _ = InvokeLanguageChangedAsync(L10n.CurrentLanguage);
    }

    public IReadOnlyList<PluginAuditEntry> GetAuditLog(string pluginId)
    {
        lock (_auditLock)
        {
            return _auditLogs.TryGetValue(pluginId, out var list)
                ? list.ToList()
                : Array.Empty<PluginAuditEntry>();
        }
    }

    public void ClearAuditLog(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
            return;

        lock (_auditLock)
        {
            _auditLogs.Remove(pluginId);
        }

        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            vm?.SyncAuditEntries(Array.Empty<PluginAuditEntry>());
        });
    }

    public bool IsPermissionGranted(string pluginId, string permission)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(permission))
            return false;

        lock (_stateLock)
        {
            if (!_stateStore.Plugins.TryGetValue(pluginId, out var state))
                return false;

            if (!state.TrustAccepted || !state.Enabled)
                return false;

            return state.GrantedPermissions.Any(p =>
                string.Equals(p, permission, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void ReloadPlugins()
    {
        EnsureHost();
        Directory.CreateDirectory(ZenithPaths.PluginsDir);
        SyncPluginsGuideFile();

        lock (_stateLock)
        {
            // Release any custom Avalonia controls owned by collectible ALCs on the UI thread before unloading
            PluginUiDispatch.Run(() =>
            {
                foreach (var p in Plugins)
                    p.CustomSettingsView = null;
            });

            UnloadAllInstancesLocked();
            _stateStore = LoadStateStore();

            var candidates = DiscoverPluginFiles(ZenithPaths.PluginsDir);
            UpdateTrackedPluginSubdirs(candidates);
            var entries = new List<PluginEntryViewModel>();

            foreach (var (filePath, runtime) in candidates)
            {
                var entry = LoadSinglePluginLocked(filePath, runtime, out var activeInstance);
                entries.Add(entry);
                if (activeInstance != null)
                {
                    if (_loadedInstances.TryGetValue(entry.Id, out var duplicate))
                    {
                        LauncherLog.Warn($"[PluginManager] Duplicate plugin ID '{entry.Id}'; replacing previous instance.");
                        try { duplicate.Dispose(); } catch { /* ignore */ }
                    }
                    _loadedInstances[entry.Id] = activeInstance;
                }
            }

            SaveStateStore(_stateStore);

            var menuItems = BuildProfileMenuItemsLocked();
            PluginUiDispatch.Run(() =>
            {
                Plugins.Clear();
                foreach (var e in entries.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                    Plugins.Add(e);

                ApplyProfileMenuItems(menuItems);
                NotifyCollectionSummaries();
                PluginFilterStateInvalidated?.Invoke();
            });
        }
    }

    public async Task<bool> InstallFromFileAsync(string sourceFilePath)
    {
        EnsureHost();
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return false;

        return await InstallMultipleFromFilesAsync([sourceFilePath]) > 0;
    }

    public async Task<int> InstallMultipleFromFilesAsync(IReadOnlyList<string> sourceFilePaths)
    {
        EnsureHost();
        if (sourceFilePaths == null || sourceFilePaths.Count == 0)
            return 0;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validCandidates = new List<(string FullPath, IPluginRuntime Runtime)>();
        int unsupportedCount = 0;

        foreach (var rawPath in sourceFilePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                continue;

            var fullSource = Path.GetFullPath(rawPath);
            if (!seen.Add(fullSource))
                continue;

            var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(fullSource));
            if (runtime == null)
            {
                unsupportedCount++;
                continue;
            }

            validCandidates.Add((fullSource, runtime));
        }

        if (validCandidates.Count == 0)
        {
            if (unsupportedCount > 0)
                _host!.ShowToast(L10n.T("plugins_unsupported_file"));
            return 0;
        }

        int installedCount = 0;
        string lastInstalledName = string.Empty;
        bool watcherSuppressed = false;

        try
        {
            for (int i = 0; i < validCandidates.Count; i++)
            {
                var (fullSource, runtime) = validCandidates[i];

                // Probe statically without executing untrusted JS or loading untrusted .NET assemblies!
                var probe = runtime.ProbeMetadata(fullSource);
                var manifest = probe.Manifest;
                var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                var accepted = await RequestTrustAsync(
                    manifest.Id,
                    manifest.Name,
                    manifest.FileName,
                    fullSource,
                    manifest.FileHash,
                    manifest.RuntimeKind,
                    isFileInstall: true,
                    isHashChanged: false,
                    hasNewPermissions: requestedPerms.Count > 0,
                    requestedPermissions: requestedPerms,
                    batchIndex: i + 1,
                    batchTotal: validCandidates.Count);

                if (!accepted)
                    continue;

                if (!watcherSuppressed)
                {
                    BeginSuppressWatcher();
                    watcherSuppressed = true;
                }

                Directory.CreateDirectory(ZenithPaths.PluginsDir);
                var destPath = Path.Combine(ZenithPaths.PluginsDir, manifest.FileName);
                if (!string.Equals(fullSource, Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(fullSource, destPath, overwrite: true);
                    CopySidecarFilesIfManaged(fullSource, destPath, manifest.RuntimeKind);
                }

                var installedHash = JsPluginRuntime.ComputeFileSha256(destPath);
                lock (_stateLock)
                {
                    _stateStore = LoadStateStore();
                    _stateStore.Plugins[manifest.Id] = new PluginStateEntry
                    {
                        Id = manifest.Id,
                        FileName = manifest.FileName,
                        Enabled = true,
                        TrustAccepted = true,
                        AcceptedHash = installedHash,
                        GrantedPermissions = new List<string>(requestedPerms),
                        RequestedPermissions = new List<string>(requestedPerms)
                    };
                    SaveStateStore(_stateStore);
                }

                installedCount++;
                lastInstalledName = manifest.Name;
            }

            if (installedCount > 0)
            {
                ReloadPlugins();
                var toastMsg = installedCount == 1
                    ? string.Format(L10n.T("plugins_installed_toast"), lastInstalledName)
                    : string.Format(L10n.T("plugins_installed_batch_toast"), installedCount);
                _host!.ShowToast(toastMsg);
            }
        }
        finally
        {
            if (watcherSuppressed)
                EndSuppressWatcher();
        }

        return installedCount;
    }

    public async Task<bool> SetPluginEnabledAsync(string pluginId, bool enabled)
    {
        EnsureHost();
        var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (vm == null)
            return false;

        if (!enabled)
        {
            PluginUiDispatch.Run(() => vm.CustomSettingsView = null);

            IReadOnlyList<PluginProfileMenuItem> menuItems;
            lock (_stateLock)
            {
                if (_stateStore.Plugins.TryGetValue(vm.Id, out var st))
                {
                    st.Enabled = false;
                    SaveStateStore(_stateStore);
                }

                if (_loadedInstances.Remove(vm.Id, out var loaded))
                {
                    PluginUiDispatch.Run(() => vm.CustomSettingsView = null);
                    try { loaded.Dispose(); } catch { /* ignore dispose errors */ }
                }

                _slotRegistry.ClearPluginSlots(vm.Id);
                DiscordPresenceService.ClearPluginOverride(vm.Id);
                menuItems = BuildProfileMenuItemsLocked();
            }

            PluginUiDispatch.Run(() =>
            {
                vm.SetEnabledSilent(false);
                vm.Status = PluginLoadStatus.Disabled;
                vm.RefreshSettingsUiState();
                ApplyProfileMenuItems(menuItems);
                NotifyCollectionSummaries();
                PluginFilterStateInvalidated?.Invoke();
            });
            return true;
        }

        if (!File.Exists(vm.SourcePath))
        {
            ReloadPlugins();
            return false;
        }

        var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(vm.SourcePath));
        var probe = runtime?.ProbeMetadata(vm.SourcePath);
        var currentHash = probe?.Manifest.FileHash ?? JsPluginRuntime.ComputeFileSha256(vm.SourcePath);
        var requestedPerms = PluginPermissions.Normalize(probe?.Manifest.Permissions);

        bool needsTrustPrompt;
        bool hashChanged = false;
        bool hasNewPerms = false;

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (_stateStore.Plugins.TryGetValue(vm.Id, out var existing))
            {
                var sameHash = existing.TrustAccepted &&
                               !string.IsNullOrEmpty(existing.AcceptedHash) &&
                               string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

                var knownRequested = new HashSet<string>(existing.RequestedPermissions ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                hasNewPerms = requestedPerms.Any(p => !knownRequested.Contains(p));
                hashChanged = !string.IsNullOrEmpty(existing.AcceptedHash) &&
                              !string.Equals(existing.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

                needsTrustPrompt = !sameHash || hasNewPerms;
            }
            else
            {
                needsTrustPrompt = true;
                hasNewPerms = requestedPerms.Count > 0;
            }
        }

        if (needsTrustPrompt)
        {
            PluginUiDispatch.Run(() =>
            {
                vm.SetEnabledSilent(false);
                vm.NeedsTrust = true;
                vm.Status = PluginLoadStatus.NeedsTrustConfirmation;
            });

            var confirmed = await RequestTrustAsync(
                vm.Id,
                vm.Name,
                vm.FileName,
                vm.SourcePath,
                currentHash,
                vm.RuntimeKind,
                isFileInstall: false,
                isHashChanged: hashChanged,
                hasNewPermissions: hasNewPerms,
                requestedPermissions: requestedPerms);

            if (!confirmed)
                return false;
        }

        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            _stateStore.Plugins.TryGetValue(vm.Id, out var prev);

            List<string> finalGranted = !needsTrustPrompt && prev != null
                ? PluginPermissions.Normalize(prev.GrantedPermissions)
                : new List<string>(requestedPerms);

            _stateStore.Plugins[vm.Id] = new PluginStateEntry
            {
                Id = vm.Id,
                FileName = vm.FileName,
                Enabled = true,
                TrustAccepted = true,
                AcceptedHash = currentHash,
                GrantedPermissions = finalGranted,
                RequestedPermissions = new List<string>(requestedPerms)
            };
            SaveStateStore(_stateStore);
        }

        ReloadPlugins();
        return true;
    }

    public Task SetPluginPermissionAsync(string pluginId, string permission, bool granted)
    {
        EnsureHost();
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(permission))
            return Task.CompletedTask;

        var normalizedPerm = permission.Trim().ToLowerInvariant();
        lock (_stateLock)
        {
            _stateStore = LoadStateStore();
            if (!_stateStore.Plugins.TryGetValue(pluginId, out var state))
                return Task.CompletedTask;

            state.GrantedPermissions = PluginPermissions.Normalize(state.GrantedPermissions);
            if (granted)
            {
                if (!state.GrantedPermissions.Contains(normalizedPerm, StringComparer.OrdinalIgnoreCase))
                    state.GrantedPermissions.Add(normalizedPerm);
            }
            else
            {
                state.GrantedPermissions.RemoveAll(p => string.Equals(p, normalizedPerm, StringComparison.OrdinalIgnoreCase));
            }

            SaveStateStore(_stateStore);
        }

        RecordAudit(
            pluginId,
            granted ? "perm.grant" : "perm.revoke",
            $"{(granted ? "Granted" : "Revoked")} '{normalizedPerm}'",
            granted ? PluginAuditOutcome.Allowed : PluginAuditOutcome.Denied);

        return Task.CompletedTask;
    }

    public void RemovePlugin(string pluginId)
    {
        EnsureHost();
        PluginEntryViewModel? vm;
        string? sourcePath = null;

        lock (_stateLock)
        {
            vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (vm != null)
            {
                PluginUiDispatch.Run(() => vm.CustomSettingsView = null);
                sourcePath = vm.SourcePath;
            }

            if (_loadedInstances.Remove(pluginId, out var active))
            {
                try { active.Dispose(); } catch { /* ignore */ }
            }

            _slotRegistry.ClearPluginSlots(pluginId);
            DiscordPresenceService.ClearPluginOverride(pluginId);

            _stateStore = LoadStateStore();
            _stateStore.Plugins.Remove(pluginId);
            SaveStateStore(_stateStore);
        }

        lock (_auditLock)
        {
            _auditLogs.Remove(pluginId);
        }

        BeginSuppressWatcher();
        try
        {
            if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
            {
                try
                {
                    var fullSource = Path.GetFullPath(sourcePath);
                    var pluginsRoot = Path.GetFullPath(ZenithPaths.PluginsDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var parentDir = Path.GetDirectoryName(fullSource);

                    File.Delete(fullSource);
                    foreach (var ext in new[] { ".plugin.json", ".deps.json", ".pdb" })
                    {
                        var sidecar = Path.ChangeExtension(fullSource, ext);
                        if (File.Exists(sidecar))
                            File.Delete(sidecar);
                    }

                    if (!string.IsNullOrWhiteSpace(parentDir) &&
                        !string.Equals(parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), pluginsRoot, StringComparison.OrdinalIgnoreCase) &&
                        parentDir.StartsWith(pluginsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(parentDir) &&
                        !Directory.EnumerateFileSystemEntries(parentDir).Any())
                    {
                        Directory.Delete(parentDir, recursive: false);
                    }
                }
                catch (Exception ex)
                {
                    LauncherLog.Error($"[PluginManager] Failed to delete plugin file '{sourcePath}': {ex.Message}");
                }
            }

            ReloadPlugins();
        }
        finally
        {
            EndSuppressWatcher();
        }
        if (vm != null)
            _host!.ShowToast(string.Format(L10n.T("plugins_removed_toast"), vm.Name));
    }

    public async Task<BeforeLaunchResult> InvokeBeforeGameLaunchAsync(InstanceModel instance, CancellationToken ct = default)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return BeforeLaunchResult.AllowedEmpty;

        var combinedArgs = new List<string>();
        var combinedEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var combinedGameArgs = new List<string>();
        bool cancelled = false;
        string? cancelReason = null;
        var instanceInfo = PluginInstanceMapper.FromModel(instance);

        foreach (var plugin in active)
        {
            ct.ThrowIfCancellationRequested();
            var perPluginCtx = new BeforeLaunchContext { Instance = instanceInfo };

            try
            {
                await plugin.InvokeBeforeGameLaunchAsync(perPluginCtx, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
                continue;
            }

            var hasJvmAdvanced = plugin.Manifest.RuntimeKind == PluginRuntimeKind.ManagedDll ||
                                 IsPermissionGranted(plugin.Manifest.Id, PluginPermissions.JvmAdvanced);

            foreach (var rawArg in perPluginCtx.ExtraJvmArgs)
            {
                if (string.IsNullOrWhiteSpace(rawArg))
                    continue;

                var trimmed = rawArg.Trim();
                if (IsAdvancedJvmArg(trimmed))
                {
                    if (hasJvmAdvanced)
                    {
                        combinedArgs.Add(trimmed);
                        RecordAudit(plugin.Manifest.Id, "jvm.advanced", $"Added '{trimmed}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            plugin.Manifest.Id,
                            "jvm.filter",
                            $"Filtered '{trimmed}' (missing {PluginPermissions.JvmAdvanced})",
                            PluginAuditOutcome.Filtered);
                    }
                }
                else
                {
                    combinedArgs.Add(trimmed);
                }
            }

            foreach (var (rawKey, rawVal) in perPluginCtx.EnvVars)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                    continue;

                var trimmedKey = rawKey.Trim();
                if (IsSensitiveEnvVar(trimmedKey))
                {
                    if (hasJvmAdvanced)
                    {
                        combinedEnv[trimmedKey] = rawVal ?? string.Empty;
                        RecordAudit(plugin.Manifest.Id, "env.advanced", $"Set '{trimmedKey}'", PluginAuditOutcome.Allowed);
                    }
                    else
                    {
                        RecordAudit(
                            plugin.Manifest.Id,
                            "env.filter",
                            $"Filtered '{trimmedKey}' (missing {PluginPermissions.JvmAdvanced})",
                            PluginAuditOutcome.Filtered);
                    }
                }
                else
                {
                    combinedEnv[trimmedKey] = rawVal ?? string.Empty;
                }
            }

            foreach (var rawGameArg in perPluginCtx.GameArgs)
            {
                if (!string.IsNullOrWhiteSpace(rawGameArg))
                    combinedGameArgs.Add(rawGameArg.Trim());
            }

            if (perPluginCtx.Cancel)
            {
                cancelled = true;
                cancelReason = perPluginCtx.CancelReason;
                RecordAudit(
                    plugin.Manifest.Id,
                    "launch.cancel",
                    string.IsNullOrWhiteSpace(cancelReason) ? "Cancelled launch" : cancelReason!,
                    PluginAuditOutcome.Filtered);
                break;
            }
        }

        return new BeforeLaunchResult(
            cancelled,
            cancelReason,
            combinedArgs.AsReadOnly(),
            combinedEnv,
            combinedGameArgs.AsReadOnly());
    }

    public static bool IsAdvancedJvmArg(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
            return false;

        var lower = arg.Trim().ToLowerInvariant();
        if (MatchesAdvancedPrefix(lower))
            return true;

        var parts = lower.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (MatchesAdvancedPrefix(part))
                return true;
        }

        return false;
    }

    private static bool MatchesAdvancedPrefix(string tokenLower)
    {
        foreach (var prefix in AdvancedJvmPrefixes)
        {
            if (tokenLower.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsSensitiveEnvVar(string key) =>
        SensitiveEnvVars.Any(s => string.Equals(s, key, StringComparison.OrdinalIgnoreCase));

    public async Task InvokeGameLaunchedAsync(InstanceModel instance)
    {
        _launchTimestamps[instance.Id] = DateTime.UtcNow;

        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceMapper.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeGameLaunchedAsync(info);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeGameExitedAsync(InstanceModel instance, int exitCode)
    {
        var hadLaunchTimestamp = _launchTimestamps.TryRemove(instance.Id, out var sessionStartUtc);
        var effectiveStartUtc = hadLaunchTimestamp ? sessionStartUtc : DateTime.UtcNow.AddMinutes(-5);

        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceMapper.FromModel(instance);
        var tailLogs = ReadInstanceTailLogs(instance.Id, 120);
        var crashReportPath = exitCode != 0
            ? FindRecentCrashReportPath(instance.Path, effectiveStartUtc)
            : null;
        var latestLogPath = ResolveLatestLogPath(instance.Path);
        var jvmErrorLogPath = exitCode != 0
            ? FindRecentJvmErrorLogPath(instance.Path, effectiveStartUtc)
            : null;
        var exitInfo = new PluginGameExitInfo
        {
            Instance = info,
            ExitCode = exitCode,
            TailLogs = tailLogs,
            CrashReportPath = crashReportPath,
            LatestLogPath = latestLogPath,
            JvmErrorLogPath = jvmErrorLogPath
        };

        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeGameExitedAsync(exitInfo);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    private static IReadOnlyList<string> ReadInstanceTailLogs(string instanceId, int maxLines)
    {
        try
        {
            var logPath = Path.Combine(ZenithPaths.AppDataDir, "logs", $"instance_{instanceId}.log");
            if (!File.Exists(logPath))
                return Array.Empty<string>();

            var lines = new Queue<string>(maxLines);
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (lines.Count == maxLines)
                    lines.Dequeue();
                lines.Enqueue(line);
            }

            return lines.ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string? FindRecentCrashReportPath(string? instancePath, DateTime sessionStartUtc)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath))
                return null;

            var crashDir = Path.Combine(instancePath, "crash-reports");
            if (!Directory.Exists(crashDir))
                return null;

            var thresholdUtc = sessionStartUtc.AddSeconds(-5);
            return Directory.EnumerateFiles(crashDir, "*.txt", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(fi => fi.LastWriteTimeUtc >= thresholdUtc)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Select(fi => fi.FullName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveLatestLogPath(string? instancePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath))
                return null;

            var latestPath = Path.Combine(instancePath, "logs", "latest.log");
            return File.Exists(latestPath) ? Path.GetFullPath(latestPath) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindRecentJvmErrorLogPath(string? instancePath, DateTime sessionStartUtc)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(instancePath) || !Directory.Exists(instancePath))
                return null;

            var thresholdUtc = sessionStartUtc.AddSeconds(-5);
            return Directory.EnumerateFiles(instancePath, "hs_err_pid*.log", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(fi => fi.LastWriteTimeUtc >= thresholdUtc)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Select(fi => fi.FullName)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public void InvokeLogReceived(string line)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            if (_loadedInstances.Count == 0)
                return;
            active = _loadedInstances.Values.Where(p => p.SubscribesToLogReceived).ToList();
        }

        foreach (var plugin in active)
        {
            try
            {
                plugin.InvokeLogReceived(line);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeInstanceCreatedAsync(InstanceModel instance)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = PluginInstanceMapper.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeInstanceCreatedAsync(info);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeInstanceDeletedAsync(string instanceId)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeInstanceDeletedAsync(instanceId);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeInstanceSelectedAsync(InstanceModel? instance)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        var info = instance == null ? null : PluginInstanceMapper.FromModel(instance);
        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeInstanceSelectedAsync(info);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeThemeChangedAsync(string accentHex)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeThemeChangedAsync(accentHex);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public async Task InvokeLanguageChangedAsync(string languageCode)
    {
        List<IPluginInstance> active;
        lock (_stateLock)
        {
            active = _loadedInstances.Values.ToList();
        }

        if (active.Count == 0)
            return;

        foreach (var plugin in active)
        {
            try
            {
                await plugin.InvokeLanguageChangedAsync(languageCode);
            }
            catch (Exception ex)
            {
                RecordPluginRuntimeError(plugin.Manifest.Id, ex);
            }
        }
    }

    public void SyncExternalConfigUpdate(string pluginId, string key, JsonElement value)
    {
        PluginUiDispatch.Run(() =>
        {
            var entry = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            var setting = entry?.Settings.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
            setting?.UpdateFromExternal(value);
        });
    }

    private void RecordAudit(string pluginId, string action, string detail, PluginAuditOutcome outcome)
    {
        var entry = new PluginAuditEntry(DateTime.UtcNow, action, detail, outcome);
        lock (_auditLock)
        {
            if (!_auditLogs.TryGetValue(pluginId, out var list))
            {
                list = new List<PluginAuditEntry>();
                _auditLogs[pluginId] = list;
            }

            list.Add(entry);
            while (list.Count > PluginEntryViewModel.MaxAuditEntries)
                list.RemoveAt(0);
        }

        if (outcome is PluginAuditOutcome.Denied or PluginAuditOutcome.Filtered or PluginAuditOutcome.Error)
            LauncherLog.Warn($"[Plugin:{pluginId}] Audit {outcome} [{action}]: {detail}");
        else
            LauncherLog.Info($"[Plugin:{pluginId}] Audit [{action}]: {detail}");

        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            vm?.AppendAuditEntry(entry);
        });
    }

    private PluginEntryViewModel LoadSinglePluginLocked(
        string filePath,
        IPluginRuntime runtime,
        out IPluginInstance? activeInstance)
    {
        activeInstance = null;
        var probe = runtime.ProbeMetadata(filePath);
        var manifest = probe.Manifest;
        var currentHash = manifest.FileHash;
        var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

        var vm = new PluginEntryViewModel(
            manifest,
            SetPluginEnabledAsync,
            RemovePlugin,
            ClearAuditLog,
            () => PluginFilterStateInvalidated?.Invoke());

        var auditSnapshot = GetAuditLog(manifest.Id);
        vm.SyncAuditEntries(auditSnapshot);

        if (!string.IsNullOrEmpty(probe.ParseError))
        {
            LauncherLog.Error($"[Plugin:{manifest.Id}] Syntax/parse error in '{manifest.FileName}': {probe.ParseError}");
        }

        if (!_stateStore.Plugins.TryGetValue(manifest.Id, out var state))
        {
            state = new PluginStateEntry
            {
                Id = manifest.Id,
                FileName = manifest.FileName,
                Enabled = false,
                TrustAccepted = false,
                AcceptedHash = string.Empty,
                GrantedPermissions = new List<string>(),
                RequestedPermissions = new List<string>(requestedPerms)
            };
            _stateStore.Plugins[manifest.Id] = state;
        }
        else
        {
            state.FileName = manifest.FileName;
            state.GrantedPermissions = PluginPermissions.Normalize(state.GrantedPermissions);
            state.RequestedPermissions = PluginPermissions.Normalize(state.RequestedPermissions);
        }

        var knownRequested = new HashSet<string>(state.RequestedPermissions, StringComparer.OrdinalIgnoreCase);
        var hasNewPermissions = requestedPerms.Any(p => !knownRequested.Contains(p));

        var hashMatches = state.TrustAccepted &&
                          !string.IsNullOrEmpty(state.AcceptedHash) &&
                          string.Equals(state.AcceptedHash, currentHash, StringComparison.OrdinalIgnoreCase);

        if (!hashMatches || hasNewPermissions)
        {
            state.TrustAccepted = false;
            state.Enabled = false;
            if (!hashMatches)
                state.GrantedPermissions.Clear();
            state.RequestedPermissions = new List<string>(requestedPerms);

            vm.SetEnabledSilent(false);
            vm.NeedsTrust = true;
            vm.Status = PluginLoadStatus.NeedsTrustConfirmation;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        vm.NeedsTrust = false;
        if (!state.Enabled)
        {
            vm.SetEnabledSilent(false);
            vm.Status = PluginLoadStatus.Disabled;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        vm.SetEnabledSilent(true);

        if (!string.IsNullOrEmpty(probe.ParseError))
        {
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = probe.ParseError;
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
            return vm;
        }

        try
        {
            var scopedHost = CreateScopedHost(manifest.Id, manifest.RuntimeKind);
            var instance = runtime.Load(filePath, currentHash, scopedHost, RecordPluginRuntimeError);
            activeInstance = instance;
            vm.ApplyManifest(instance.Manifest);
            vm.Status = PluginLoadStatus.Loaded;
            vm.LastError = null;

            Control? customView = null;
            try
            {
                customView = instance.CreateCustomSettingsView();
            }
            catch (Exception viewEx)
            {
                RecordPluginRuntimeError(instance.Manifest.Id, viewEx);
            }
            vm.CustomSettingsView = customView;

            PopulateSettingsAndPermissionsFromMetadata(vm, instance.Manifest.Id, instance.SettingsSchema, instance.Manifest.Permissions, state);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"[Plugin:{manifest.Id}] Failed to load '{manifest.FileName}': {ex}");
            RecordAudit(manifest.Id, "plugin.load", ex.Message, PluginAuditOutcome.Error);
            vm.Status = PluginLoadStatus.Error;
            vm.LastError = ex.Message;
            vm.SyncAuditEntries(GetAuditLog(manifest.Id));
            PopulateSettingsAndPermissionsFromMetadata(vm, manifest.Id, probe.SettingsSchema, manifest.Permissions, state);
        }

        return vm;
    }

    private IPluginHost CreateScopedHost(string pluginId, PluginRuntimeKind runtimeKind)
    {
        if (_host is PluginHostBridge bridge)
        {
            return new PluginScopedHost(
                pluginId,
                bridge,
                (pid, perm) => runtimeKind == PluginRuntimeKind.ManagedDll || IsPermissionGranted(pid, perm),
                RecordAudit,
                _slotRegistry,
                isFullTrust: runtimeKind == PluginRuntimeKind.ManagedDll);
        }
        return _host!;
    }

    private void PopulateSettingsAndPermissionsFromMetadata(
        PluginEntryViewModel vm,
        string pluginId,
        IReadOnlyList<PluginSettingSchema> settingsSchema,
        IEnumerable<string> declaredPermissions,
        PluginStateEntry state)
    {
        var saved = _host!.LoadPluginConfig(pluginId);
        vm.Settings.Clear();

        foreach (var schema in settingsSchema)
        {
            JsonElement? initial = saved.TryGetValue(schema.Key, out var existing) ? existing : null;
            var item = new PluginSettingItem(
                schema,
                initial,
                onChanged: (key, val) => OnSettingChangedFromUi(pluginId, key, val),
                onButton: key => _ = OnSettingButtonFromUiAsync(pluginId, key));
            vm.Settings.Add(item);
        }

        vm.Permissions.Clear();
        var declared = PluginPermissions.Normalize(declaredPermissions);
        foreach (var perm in declared)
        {
            var isGranted = state.GrantedPermissions.Any(g => string.Equals(g, perm, StringComparison.OrdinalIgnoreCase));
            var permItem = new PluginPermissionItem(
                perm,
                isGranted,
                onChanged: (p, val) => _ = SetPluginPermissionAsync(pluginId, p, val));
            vm.Permissions.Add(permItem);
        }

        vm.RefreshSettingsUiState();
    }

    private void OnSettingChangedFromUi(string pluginId, string key, object? value)
    {
        try
        {
            var current = _host!.LoadPluginConfig(pluginId);
            current[key] = PluginJsonHelper.ToJsonElement(value);
            _host.SavePluginConfig(pluginId, current);

            IPluginInstance? loaded;
            lock (_stateLock)
            {
                _loadedInstances.TryGetValue(pluginId, out loaded);
            }
            loaded?.NotifySettingChanged(key, value);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(pluginId, ex);
        }
    }

    private async Task OnSettingButtonFromUiAsync(string pluginId, string key)
    {
        try
        {
            IPluginInstance? loaded;
            lock (_stateLock)
            {
                _loadedInstances.TryGetValue(pluginId, out loaded);
            }

            if (loaded == null)
            {
                _host!.ShowToast(L10n.T("plugins_enable_to_run_action"));
                return;
            }

            await loaded.InvokeSettingButtonAsync(key);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(pluginId, ex);
        }
    }

    private List<PluginProfileMenuItem> BuildProfileMenuItemsLocked()
    {
        var list = new List<PluginProfileMenuItem>();
        foreach (var plugin in _loadedInstances.Values)
        {
            foreach (var action in plugin.ProfileActions)
            {
                var capturedAction = action;
                var cmd = new RelayCommand<object?>(param =>
                {
                    var target = param as InstanceModel ?? ResolveFallbackContextInstance?.Invoke();
                    if (target == null)
                        return;

                    _ = ExecutePluginProfileActionAsync(capturedAction, target);
                });

                list.Add(new PluginProfileMenuItem(
                    action.PluginId,
                    action.ActionId,
                    action.Title,
                    cmd));
            }
        }

        return list;
    }

    private void ApplyProfileMenuItems(IReadOnlyList<PluginProfileMenuItem> items)
    {
        ProfileMenuItems.Clear();
        foreach (var item in items)
            ProfileMenuItems.Add(item);
    }

    private void OnExecuteProfileActionCommand(object? parameter)
    {
        // Executed per-item via PluginProfileMenuItem.ExecuteCommand.
    }

    private async Task ExecutePluginProfileActionAsync(PluginProfileActionDefinition action, InstanceModel instance)
    {
        try
        {
            await action.ExecuteAsync(instance);
        }
        catch (Exception ex)
        {
            RecordPluginRuntimeError(action.PluginId, ex);
        }
    }

    private void RecordPluginRuntimeError(string pluginId, Exception ex)
    {
        LauncherLog.Error($"[Plugin:{pluginId}] Runtime error: {ex.Message}");
        RecordAudit(pluginId, "runtime.error", ex.Message, PluginAuditOutcome.Error);
        PluginUiDispatch.Run(() =>
        {
            var vm = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (vm != null)
            {
                vm.LastError = ex.Message;
                if (vm.Status == PluginLoadStatus.Loaded)
                    vm.Status = PluginLoadStatus.Error;
            }
        });
    }

    private async Task<bool> RequestTrustAsync(
        string pluginId,
        string displayName,
        string fileName,
        string sourcePath,
        string fileHash,
        PluginRuntimeKind runtimeKind,
        bool isFileInstall,
        bool isHashChanged,
        bool hasNewPermissions,
        IReadOnlyList<string> requestedPermissions,
        int batchIndex = 1,
        int batchTotal = 1)
    {
        var handler = TrustConfirmationHandler;
        if (handler == null)
            return false;

        var request = new PluginTrustRequest
        {
            PluginId = pluginId,
            DisplayName = displayName,
            FileName = fileName,
            SourcePath = sourcePath,
            FileHash = fileHash,
            RuntimeKind = runtimeKind,
            IsFileInstall = isFileInstall,
            IsHashChanged = isHashChanged,
            HasNewPermissions = hasNewPermissions,
            RequestedPermissions = requestedPermissions,
            BatchIndex = batchIndex,
            BatchTotal = batchTotal,
            Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };

        return await handler(request);
    }

    private static void CopySidecarFilesIfManaged(string sourceDll, string destDll, PluginRuntimeKind kind)
    {
        if (kind != PluginRuntimeKind.ManagedDll)
            return;

        foreach (var ext in new[] { ".plugin.json", ".deps.json", ".pdb" })
        {
            var srcSidecar = Path.ChangeExtension(sourceDll, ext);
            if (File.Exists(srcSidecar))
            {
                var dstSidecar = Path.ChangeExtension(destDll, ext);
                File.Copy(srcSidecar, dstSidecar, overwrite: true);
            }
        }
    }

    private List<(string FilePath, IPluginRuntime Runtime)> DiscoverPluginFiles(string directory)
    {
        var result = new List<(string, IPluginRuntime)>();
        if (!Directory.Exists(directory))
            return result;

        foreach (var file in Directory.EnumerateFiles(directory, "*.*", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(file));
            if (runtime == null)
                continue;

            if (runtime is DotNetPluginRuntime && !DotNetPluginRuntime.IsManagedPluginEntryAssembly(file))
                continue;

            result.Add((file, runtime));
        }

        // Also discover multi-file .NET plugin bundles placed inside direct subfolders (e.g. plugins/<id>/MyPlugin.dll),
        // skipping helper dependency DLLs and non-plugin files stored inside plugin data directories.
        foreach (var subDir in Directory.EnumerateDirectories(directory)
                     .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var sidecarNames = Directory.EnumerateFiles(subDir, "*.plugin.json", SearchOption.TopDirectoryOnly)
                .Select(p => Path.GetFileName(p)[..^".plugin.json".Length])
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.EnumerateFiles(subDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var runtime = _runtimes.FirstOrDefault(r => r.CanHandle(file));
                if (runtime == null)
                    continue;

                if (sidecarNames.Count > 0)
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (!sidecarNames.Contains(stem))
                        continue;
                }
                else if (runtime is DotNetPluginRuntime && !DotNetPluginRuntime.IsManagedPluginEntryAssembly(file))
                {
                    continue;
                }

                result.Add((file, runtime));
            }
        }

        return result;
    }

    public int SeedBundledPlugins(string? bundledDirOverride = null)
    {
        var sourceRoot = !string.IsNullOrWhiteSpace(bundledDirOverride)
            ? bundledDirOverride
            : Path.Combine(AppContext.BaseDirectory, "BundledPlugins");

        if (!Directory.Exists(sourceRoot))
            return 0;

        var fullSourceRoot = Path.GetFullPath(sourceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var discovered = DiscoverPluginFiles(fullSourceRoot);
        if (discovered.Count == 0)
            return 0;

        int seededCount = 0;
        BeginSuppressWatcher();
        try
        {
            Directory.CreateDirectory(ZenithPaths.PluginsDir);

            lock (_stateLock)
            {
                _stateStore = LoadStateStore();
                var seededSet = new HashSet<string>(_stateStore.SeededBundledPluginIds, StringComparer.OrdinalIgnoreCase);
                bool stateDirty = false;

                foreach (var (sourceFile, runtime) in discovered)
                {
                    PluginMetadataProbeResult probe;
                    try
                    {
                        probe = runtime.ProbeMetadata(sourceFile);
                    }
                    catch (Exception ex)
                    {
                        LauncherLog.Warn($"[PluginManager] Failed probing bundled plugin '{sourceFile}': {ex.Message}");
                        continue;
                    }

                    var manifest = probe.Manifest;
                    if (string.IsNullOrWhiteSpace(manifest.Id) || seededSet.Contains(manifest.Id))
                        continue;

                    var fullSource = Path.GetFullPath(sourceFile);
                    var srcDir = Path.GetDirectoryName(fullSource)!
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    bool inSubfolder = !string.Equals(srcDir, fullSourceRoot, StringComparison.OrdinalIgnoreCase);

                    string destFile;
                    if (inSubfolder)
                    {
                        var relFolder = Path.GetRelativePath(fullSourceRoot, srcDir);
                        var destSubDir = Path.Combine(ZenithPaths.PluginsDir, relFolder);
                        Directory.CreateDirectory(destSubDir);
                        foreach (var entryFile in Directory.EnumerateFiles(srcDir, "*", SearchOption.TopDirectoryOnly))
                        {
                            var targetEntry = Path.Combine(destSubDir, Path.GetFileName(entryFile));
                            if (!File.Exists(targetEntry))
                                File.Copy(entryFile, targetEntry, overwrite: false);
                        }
                        destFile = Path.Combine(destSubDir, Path.GetFileName(fullSource));
                    }
                    else
                    {
                        destFile = Path.Combine(ZenithPaths.PluginsDir, Path.GetFileName(fullSource));
                        if (!File.Exists(destFile))
                        {
                            File.Copy(fullSource, destFile, overwrite: false);
                            CopySidecarFilesIfManaged(fullSource, destFile, manifest.RuntimeKind);
                        }
                    }

                    var installedHash = File.Exists(destFile)
                        ? JsPluginRuntime.ComputeFileSha256(destFile)
                        : manifest.FileHash;
                    var requestedPerms = PluginPermissions.Normalize(manifest.Permissions);

                    seededSet.Add(manifest.Id);
                    _stateStore.SeededBundledPluginIds.Add(manifest.Id);
                    if (!_stateStore.Plugins.ContainsKey(manifest.Id))
                    {
                        _stateStore.Plugins[manifest.Id] = new PluginStateEntry
                        {
                            Id = manifest.Id,
                            FileName = Path.GetFileName(destFile),
                            Enabled = false,
                            TrustAccepted = string.Equals(installedHash, manifest.FileHash, StringComparison.OrdinalIgnoreCase),
                            AcceptedHash = installedHash,
                            GrantedPermissions = new List<string>(requestedPerms),
                            RequestedPermissions = new List<string>(requestedPerms)
                        };
                    }

                    stateDirty = true;
                    seededCount++;
                }

                if (stateDirty)
                    SaveStateStore(_stateStore);
            }
        }
        finally
        {
            EndSuppressWatcher();
        }

        return seededCount;
    }

    public static bool SyncPluginsGuideFile(string? sourceGuideOverride = null)
    {
        try
        {
            var sourcePath = !string.IsNullOrWhiteSpace(sourceGuideOverride)
                ? sourceGuideOverride
                : Path.Combine(AppContext.BaseDirectory, "PLUGINS_AI_GUIDE.md");

            if (!File.Exists(sourcePath))
                return false;

            Directory.CreateDirectory(ZenithPaths.PluginsDir);
            var destPath = Path.Combine(ZenithPaths.PluginsDir, "PLUGINS_AI_GUIDE.md");

            var sourceHash = ComputeStreamSha256(sourcePath);
            if (File.Exists(destPath))
            {
                var existingHash = ComputeStreamSha256(destPath);
                if (string.Equals(sourceHash, existingHash, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var tempPath = $"{destPath}.{Guid.NewGuid():N}.tmp";
            File.Copy(sourcePath, tempPath, overwrite: true);
            FileRetry.MoveFile(tempPath, destPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed to sync PLUGINS_AI_GUIDE.md: {ex.Message}");
            return false;
        }
    }

    private static string ComputeStreamSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    private static PluginsStateStore LoadStateStore()
    {
        var path = ZenithPaths.PluginsStateFilePath;
        if (!File.Exists(path))
            return new PluginsStateStore();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new PluginsStateStore();

            var parsed = JsonSerializer.Deserialize(json, LauncherJsonContext.Default.PluginsStateStore);
            if (parsed == null)
                return new PluginsStateStore();

            parsed.Plugins = new Dictionary<string, PluginStateEntry>(
                parsed.Plugins ?? new Dictionary<string, PluginStateEntry>(),
                StringComparer.OrdinalIgnoreCase);
            parsed.SeededBundledPluginIds ??= new List<string>();
            return parsed;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[PluginManager] Failed to parse plugins_state.json ({ex.Message}); resetting state store.");
            return new PluginsStateStore();
        }
    }

    private static void SaveStateStore(PluginsStateStore store)
    {
        var json = JsonSerializer.Serialize(store, LauncherJsonContext.Default.PluginsStateStore);
        AtomicFileWriter.WriteAllText(ZenithPaths.PluginsStateFilePath, json);
    }

    private void UnloadAllInstancesLocked()
    {
        foreach (var instance in _loadedInstances.Values)
        {
            try { instance.Dispose(); } catch { /* ignore dispose failure */ }
        }
        _loadedInstances.Clear();
        _slotRegistry.ClearAll();
        DiscordPresenceService.ClearPluginOverride();
    }

    private void NotifyCollectionSummaries()
    {
        OnPropertyChanged(nameof(HasPlugins));
        OnPropertyChanged(nameof(HasProfileMenuItems));
        OnPropertyChanged(nameof(LoadedPluginsCount));
        NotifySlotCollections();
    }

    private void EnsureHost()
    {
        if (_host == null)
            throw new InvalidOperationException("PluginManager must be initialized with an IPluginHost first.");
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        StopPluginsWatcher();
        if (_eventsHooked)
        {
            _eventsHooked = false;
            ZenithTheme.ThemeApplied -= OnHostThemeApplied;
            L10n.LanguageChanged -= OnHostLanguageChanged;
        }
        _slotRegistry.SlotsChanged -= OnSlotRegistryChanged;
        try
        {
            PluginUiDispatch.Run(() =>
            {
                foreach (var p in Plugins)
                    p.CustomSettingsView = null;
                Plugins.Clear();
                ProfileMenuItems.Clear();
            });
        }
        catch
        {
            // Ignore UI dispatch errors during app shutdown
        }
        lock (_stateLock)
        {
            UnloadAllInstancesLocked();
        }
        foreach (var runtime in _runtimes)
        {
            try { runtime.Dispose(); } catch { /* ignore */ }
        }
    }
}
