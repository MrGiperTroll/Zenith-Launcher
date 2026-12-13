using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.ViewModels.Components;
using ZenithLauncher.ViewModels.Dialogs;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    private void WireGameEvents()
    {
        _launchService.GameLaunched += OnGameStarted;
        _launchService.GameExited += OnGameStopped;
        if (_launchService is IGameOutputSource source)
        {
            source.SessionStarted += OnSessionStarted;
            source.GameLog += PluginsManager.InvokeGameLog;
            source.SessionEnded += OnSessionEnded;
        }
        else _launchService.LogReceived += PluginsManager.InvokeLogReceived;
    }

    private void UnwireGameEvents()
    {
        _launchService.GameLaunched -= OnGameStarted;
        _launchService.GameExited -= OnGameStopped;
        if (_launchService is IGameOutputSource source)
        {
            source.SessionStarted -= OnSessionStarted;
            source.GameLog -= PluginsManager.InvokeGameLog;
            source.SessionEnded -= OnSessionEnded;
        }
        else _launchService.LogReceived -= PluginsManager.InvokeLogReceived;
    }

    private void OnSessionStarted(InstanceModel instance, string sessionId) =>
        _ = PluginsManager.InvokeGameLaunchedAsync(instance, sessionId);

    private void OnSessionEnded(InstanceModel instance, string sessionId, int code, string[] tail) =>
        _ = PluginsManager.InvokeGameExitedAsync(instance, code, sessionId, tail);

    private void OnGameStarted(InstanceModel instance, string accountType)
    {
        DiscordPresenceService.SetPlaying(instance.Name, instance.Version, accountType, DateTime.UtcNow);
        if (_launchService is not IGameOutputSource) _ = PluginsManager.InvokeGameLaunchedAsync(instance);
    }

    private void OnGameStopped(InstanceModel instance, int code)
    {
        DiscordPresenceService.SetBrowsingProfiles();
        if (_launchService is not IGameOutputSource) _ = PluginsManager.InvokeGameExitedAsync(instance, code);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isDisposed && !IsConsoleDialogOpen) Console.ClearLogs();
        });
    }

    public PluginManager PluginsManager { get; } = new();
    public PluginModalCoordinator PluginModals { get; } = new();
    internal PluginServiceRegistry PluginServices { get; } = new();
    internal PluginThemeAndStyleService PluginThemeService { get; } = new();
    internal PluginVisualPatchService VisualPatchService { get; } = new();
    public ObservableCollection<PluginProfileMenuItem> PluginProfileActions => PluginsManager.ProfileMenuItems;
    public bool HasPluginProfileActions => PluginsManager.HasProfileMenuItems;
    public InstanceModel? ContextMenuTargetInstance { get; set; }

    [ObservableProperty] private bool _isPluginTrustModalOpen;
    [ObservableProperty] private string _pluginTrustName = string.Empty;
    [ObservableProperty] private string _pluginTrustFileName = string.Empty;
    [ObservableProperty] private string _pluginTrustHash = string.Empty;
    [ObservableProperty] private string _pluginTrustBatchDisplay = string.Empty;
    [ObservableProperty] private string _pluginTrustRawPermissionsText = string.Empty;
    [ObservableProperty] private bool _hasPluginTrustBatch;
    [ObservableProperty] private bool _isPluginTrustDetailsExpanded;
    [ObservableProperty] private bool _pluginTrustIsHashChanged;
    [ObservableProperty] private bool _pluginTrustHasPermissions;
    [ObservableProperty] private bool _pluginTrustHasNewPermissions;
    [ObservableProperty] private bool _pluginTrustIsManagedDll;
    public ObservableCollection<PluginTrustPermissionItem> PluginTrustPermissions { get; } = new();
    private TaskCompletionSource<bool>? _pendingPluginTrustTcs;

    [ObservableProperty] private bool _isPluginDetailsModalOpen;
    [ObservableProperty] private PluginEntryViewModel? _inspectedPlugin;

    public ObservableCollection<PluginSidebarPageItem> PluginSidebarPages => PluginsManager.SidebarPages;
    public ObservableCollection<PluginHomeWidgetItem> PluginTopHomeWidgets => PluginsManager.TopHomeWidgets;
    public ObservableCollection<PluginHomeWidgetItem> PluginBottomHomeWidgets => PluginsManager.BottomHomeWidgets;
    public ObservableCollection<PluginOverlayItem> PluginOverlays => PluginsManager.Overlays;

    public bool HasPluginSidebarPages => PluginsManager.HasSidebarPages;
    public bool HasPluginTopHomeWidgets => PluginsManager.HasTopHomeWidgets;
    public bool HasPluginBottomHomeWidgets => PluginsManager.HasBottomHomeWidgets;
    public bool HasPluginOverlays => PluginsManager.HasOverlays;

    [ObservableProperty] private Control? _activePluginSidebarContent;

    private void WirePluginManagerEvents()
    {
        PluginsManager.ResolveFallbackContextInstance = () => ContextMenuTargetInstance ?? SelectedInstance;
        PluginsManager.TrustConfirmationHandler = request =>
        {
            PluginUiDispatch.Run(() =>
            {
                _pendingPluginTrustTcs?.TrySetResult(false);
                _pendingPluginTrustTcs = request.Completion;
                PluginTrustName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.PluginId : request.DisplayName;
                PluginTrustFileName = request.FileName;
                PluginTrustHash = request.FileHash;
                HasPluginTrustBatch = request.BatchTotal > 1;
                PluginTrustBatchDisplay = request.BatchTotal > 1 ? $"{request.BatchIndex} / {request.BatchTotal}" : string.Empty;
                PluginTrustIsHashChanged = request.IsHashChanged;
                PluginTrustHasNewPermissions = request.HasNewPermissions;
                PluginTrustIsManagedDll = request.RuntimeKind == PluginRuntimeKind.ManagedDll;
                PluginTrustPermissions.Clear();
                foreach (var perm in request.RequestedPermissions)
                    PluginTrustPermissions.Add(new PluginTrustPermissionItem(perm));
                PluginTrustHasPermissions = PluginTrustPermissions.Count > 0;
                PluginTrustRawPermissionsText = PluginTrustHasPermissions
                    ? string.Join(", ", request.RequestedPermissions)
                    : string.Empty;
                IsPluginTrustDetailsExpanded = false;
                IsPluginTrustModalOpen = true;
            });
            return request.Completion.Task;
        };

        PluginsManager.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PluginManager.HasProfileMenuItems))
                OnPropertyChanged(nameof(HasPluginProfileActions));
            else if (e.PropertyName is nameof(PluginManager.HasSidebarPages))
                OnPropertyChanged(nameof(HasPluginSidebarPages));
            else if (e.PropertyName is nameof(PluginManager.HasTopHomeWidgets))
                OnPropertyChanged(nameof(HasPluginTopHomeWidgets));
            else if (e.PropertyName is nameof(PluginManager.HasBottomHomeWidgets))
                OnPropertyChanged(nameof(HasPluginBottomHomeWidgets));
            else if (e.PropertyName is nameof(PluginManager.HasOverlays))
                OnPropertyChanged(nameof(HasPluginOverlays));
        };

        PluginsManager.UiSlotsChanged += OnPluginUiSlotsChanged;
        PluginsManager.Plugins.CollectionChanged += (_, _) =>
        {
            if (IsPluginDetailsModalOpen && InspectedPlugin != null)
            {
                var updated = PluginsManager.Plugins.FirstOrDefault(p => string.Equals(p.Id, InspectedPlugin.Id, StringComparison.OrdinalIgnoreCase));
                if (updated == null)
                    ClosePluginDetails();
                else if (!ReferenceEquals(updated, InspectedPlugin))
                    InspectedPlugin = updated;
            }
        };
    }

    private void InitializePluginHostBridge(bool seedBundledPlugins)
    {
        var pluginHost = new PluginHostBridge(
            _instanceService,
            _accountService,
            showToast: msg => ShowToast(msg),
            showToastWithTone: (msg, tone) => ShowToast(msg, tone),
            showDialog: (title, msg) => ShowInfoDialog(title, msg),
            copyToClipboard: CopyPluginTextToClipboard,
            onConfigUpdated: (id, key, val) => PluginsManager.SyncExternalConfigUpdate(id, key, val),
            onAccountsChanged: () => RefreshState(),
            getLauncherVersion: () => WindowTitle,
            launchInstance: LaunchPluginInstanceAsync,
            killInstance: KillPluginInstance,
            openInstanceSettings: OpenPluginInstanceSettings,
            onInstanceMutated: NotifyPluginInstanceMutated);

        PluginServices.Register<IInstanceService>(_instanceService);
        PluginServices.Register<ILaunchService>(_launchService);
        PluginServices.Register<IAccountService>(_accountService);
        PluginServices.Register(_modLoaderService);
        PluginServices.Register(PluginsManager);
        PluginServices.Register(PluginServices);
        PluginServices.Register(PluginModals);
        PluginServices.Register(PluginThemeService);
        PluginServices.Register(VisualPatchService);
        PluginServices.Register(pluginHost.CatalogResolver);
        PluginServices.Register(pluginHost.JavaInventory);
        PluginServices.Register<IPluginJavaService>(pluginHost.JavaInventory);
        PluginServices.Register(this);
        PluginServices.Register<IPluginHost>(pluginHost);

        pluginHost.AttachV2Services(PluginServices, PluginModals, PluginThemeService, VisualPatchService);
        PluginsManager.Initialize(pluginHost, seedBundledPlugins);
    }

    internal void RegisterMainWindowService(Window? window)
    {
        if (window == null)
        {
            PluginServices.Unregister<Window>();
            PluginServices.Unregister<Views.MainWindow>();
            return;
        }

        PluginServices.Register<Window>(window);
        if (window is Views.MainWindow mw)
            PluginServices.Register(mw);

        Dispatcher.UIThread.Post(() => _ = PluginsManager.PromptUpgradedBundledPluginsAsync());
    }

    [RelayCommand]
    private void SelectPluginSidebarPage(PluginSidebarPageItem? item)
    {
        if (item == null)
            return;

        Navigation.NavigateToPluginPage(item.FullId, item.Title);
    }

    private void SyncActivePluginSidebarPage()
    {
        var activeId = Navigation?.IsPluginPageView == true ? Navigation.ActivePluginPageId : null;
        if (string.IsNullOrEmpty(activeId))
        {
            foreach (var p in PluginsManager.SidebarPages)
                p.IsActive = false;
            ActivePluginSidebarContent = null;
            return;
        }

        var match = PluginsManager.SidebarPages.FirstOrDefault(p =>
            string.Equals(p.FullId, activeId, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            foreach (var p in PluginsManager.SidebarPages)
                p.IsActive = false;
            ActivePluginSidebarContent = null;
            if (Navigation?.IsPluginPageView == true)
                Navigation.NavigateToProfiles();
            return;
        }

        foreach (var p in PluginsManager.SidebarPages)
            p.IsActive = ReferenceEquals(p, match);

        ActivePluginSidebarContent = match.ResolveContent((pluginId, ex) =>
            LauncherLog.Error($"[Plugin:{pluginId}] Failed creating sidebar page: {ex}"));
    }

    private void OnPluginUiSlotsChanged()
    {
        OnPropertyChanged(nameof(HasPluginSidebarPages));
        OnPropertyChanged(nameof(HasPluginTopHomeWidgets));
        OnPropertyChanged(nameof(HasPluginBottomHomeWidgets));
        OnPropertyChanged(nameof(HasPluginOverlays));
        SyncActivePluginSidebarPage();
    }

    [RelayCommand]
    public void TogglePluginTrustDetails() => IsPluginTrustDetailsExpanded = !IsPluginTrustDetailsExpanded;

    [RelayCommand]
    public void OpenPluginDetails(PluginEntryViewModel? plugin)
    {
        if (plugin == null)
            return;

        InspectedPlugin = plugin;
        IsPluginDetailsModalOpen = true;
    }

    [RelayCommand]
    public void ClosePluginDetails()
    {
        IsPluginDetailsModalOpen = false;
        InspectedPlugin = null;
    }

    [RelayCommand]
    public void RemoveInspectedPlugin()
    {
        var plugin = InspectedPlugin;
        ClosePluginDetails();
        if (plugin != null)
            PluginsManager.RemovePlugin(plugin.Id);
    }

    [RelayCommand]
    public void ConfirmPluginTrust()
    {
        IsPluginTrustModalOpen = false;
        var tcs = _pendingPluginTrustTcs;
        _pendingPluginTrustTcs = null;
        tcs?.TrySetResult(true);
    }

    [RelayCommand]
    public void CancelPluginTrust()
    {
        IsPluginTrustModalOpen = false;
        var tcs = _pendingPluginTrustTcs;
        _pendingPluginTrustTcs = null;
        tcs?.TrySetResult(false);
    }

    private Task<bool> LaunchPluginInstanceAsync(string instanceId, PluginLaunchOptions? options)
    {
        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        if (inst == null)
            return Task.FromResult(false);

        var argParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(options?.QuickPlayServer))
        {
            var qp = LaunchViewModel.BuildQuickPlayMultiplayerArg(inst.Version, options.QuickPlayServer);
            if (!string.IsNullOrWhiteSpace(qp))
                argParts.Add(qp);
        }

        if (options?.ExtraGameArgs is { Count: > 0 })
        {
            foreach (var arg in options.ExtraGameArgs)
            {
                if (!string.IsNullOrWhiteSpace(arg))
                    argParts.Add(arg.Trim());
            }
        }

        var extraArgs = argParts.Count > 0 ? string.Join(' ', argParts) : null;
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            return Launch.LaunchSpecificInstanceWithResultAsync(inst, extraArgs);

        return Dispatcher.UIThread.InvokeAsync(() => Launch.LaunchSpecificInstanceWithResultAsync(inst, extraArgs));
    }

    private bool KillPluginInstance(string instanceId)
    {
        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        if (inst == null || (!inst.IsRunning && !Launch.IsInstanceLaunching(inst.Id)))
            return false;

        void Stop() => Launch.StopInstance(inst);
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Stop();
        else
            Dispatcher.UIThread.Post(Stop);

        return true;
    }

    private void OpenPluginInstanceSettings(string instanceId, string? tab)
    {
        var inst = _instanceService.GetInstances()
            .FirstOrDefault(i => string.Equals(i.Id, instanceId, StringComparison.OrdinalIgnoreCase));
        if (inst == null)
            return;

        var targetTab = string.IsNullOrWhiteSpace(tab) ? "Settings" : tab.Trim();
        void Navigate() => Navigation?.NavigateToEditInstance(inst, targetTab);
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Navigate();
        else
            Dispatcher.UIThread.Post(Navigate);
    }

    private void NotifyPluginInstanceMutated(string instanceId)
    {
        void Sync()
        {
            if (CurrentEditInstanceVm != null &&
                string.Equals(CurrentEditInstanceVm.Instance.Id, instanceId, StringComparison.OrdinalIgnoreCase))
            {
                CurrentEditInstanceVm.SyncExternalInstanceChanges();
            }
            RefreshState();
        }

        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Sync();
        else
            Dispatcher.UIThread.Post(Sync);
    }

    private static void CopyPluginTextToClipboard(string text) => _ = CopyPluginTextToClipboardAsync(text);

    private static async Task CopyPluginTextToClipboardAsync(string text)
    {
        try
        {
            await TryCopyTextToClipboardAsync(text);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Plugin clipboard copy failed: {ex.Message}");
        }
    }
}
