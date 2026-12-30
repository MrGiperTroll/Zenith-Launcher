using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins.Ui;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _observedVm;
    private LauncherNavPage? _lastAnimatedPage;
    private object? _lastPageVmInstance;
    private bool _isPageMotionReady;
    private bool _launchBarVisible;


    public MainWindow()
    {
        InitializeComponent();
        Opacity = 1.0;
        ZenithMotion.RegisterWindow(this);
        if (Services.Localization.TranslationEditorService.IsEnabled)
            Dialogs.TranslationEditorOverlay.Attach(this);
        KeyDown += OnLaunchShortcut;

        foreach (var pane in GetAllPagePanes())
        {
            pane.PropertyChanged += OnPagePanePropertyChanged;
        }

        DataContextChanged += OnMainDataContextChanged;
        Activated += OnMainWindowActivated;
        Closed += OnMainWindowClosed;
        TitleUpdateBtn.PointerEntered += (_, _) => SetTitleUpdateExpanded(true);
        TitleUpdateBtn.PointerExited += (_, _) => SetTitleUpdateExpanded(false);
        TitleUpdateBtn.GotFocus += (_, _) => SetTitleUpdateExpanded(true);
        TitleUpdateBtn.LostFocus += (_, _) => SetTitleUpdateExpanded(false);

        PropertyChanged += (s, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                StartupOverlay.Finish();
                UpdateWindowChromeState();
            }
        };
    }

    private void SetTitleUpdateExpanded(bool expanded)
    {
        if (expanded || TitleUpdateBtn.IsPointerOver || TitleUpdateBtn.IsFocused)
        {
            TitleUpdateLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            TitleUpdateLabelHost.Width = Math.Ceiling(TitleUpdateLabel.DesiredSize.Width);
            TitleUpdateLabelHost.Opacity = 1;
            return;
        }

        TitleUpdateLabelHost.Width = 0;
        TitleUpdateLabelHost.Opacity = 0;
    }

    private Control[] GetAllPagePanes() =>
    [
        ProfilesPane,
        ModpacksPane,
        EditInstancePane,
        SettingsPane,
        ServerManagerPane,
        AccountsPane,
        CreateProfilePane,
        PluginPagePane
    ];

    private void OnMainDataContextChanged(object? sender, EventArgs e)
    {
        _isPageMotionReady = false;

        if (_observedVm != null)
        {
            _observedVm.PropertyChanged -= OnMainVmPropertyChanged;
            _observedVm.VisualPatchService.ClearMountedScreens();
            _observedVm.RegisterMainWindowService(null);
            _observedVm.AttachSnowOcclusionProbe(null);
            _observedVm = null;
        }

        _lastPageVmInstance = null;
        if (DataContext is MainWindowViewModel vm)
        {
            _observedVm = vm;
            _lastAnimatedPage = vm.CurrentPage;
            _lastPageVmInstance = GetPageSubVm(vm, vm.CurrentPage);
            vm.PropertyChanged += OnMainVmPropertyChanged;
            vm.RegisterMainWindowService(this);
            vm.AttachSnowOcclusionProbe(() => HasVisibleModalOverlay(ConsoleDrawer) || HasVisibleModalOverlay(ModalsHost) || HasVisibleModalOverlay(EditInstancePane));
            MountStaticScreens(vm);
            _launchBarVisible = vm.IsLaunchBarVisible;
            ZenithMotion.SyncVisibilityImmediate(BottomBarHost, _launchBarVisible);
            vm.VisualPatchService.ApplyVisualPatchesOnly(LauncherScreenId.MainWindow, this);
            SyncSecondaryPanes(vm);
            _isPageMotionReady = true;
        }
    }

    private void OnMainWindowActivated(object? sender, EventArgs e)
    {
        _observedVm?.TriggerThrottledDiskSync();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        AdaptWindowToScreenWorkingArea();
        StartupOverlay.PlayOnce(this, BrandMark, () =>
        {
            if (DataContext is MainWindowViewModel { IsSetupOpen: true } vm)
                vm.IsSetupVisible = true;
        });
    }

    private void AdaptWindowToScreenWorkingArea()
    {
        if (WindowState != WindowState.Normal)
            return;

        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        if (screen == null)
            return;

        double scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        double workingWidthDip = screen.WorkingArea.Width / scaling;
        double workingHeightDip = screen.WorkingArea.Height / scaling;
        if (workingWidthDip <= 0 || workingHeightDip <= 0)
            return;

        if (ApplyWorkingAreaBounds(workingWidthDip, workingHeightDip))
        {
            int widthPx = (int)Math.Round(Width * scaling);
            int heightPx = (int)Math.Round(Height * scaling);
            int x = screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - widthPx) / 2);
            int y = screen.WorkingArea.Y + Math.Max(0, (screen.WorkingArea.Height - heightPx) / 2);
            Position = new PixelPoint(x, y);
        }
    }

    internal static (double Width, double Height, double MinWidth, double MinHeight) ComputeAdaptedWindowBounds(
        double currentWidth,
        double currentHeight,
        double minWidth,
        double minHeight,
        double workingWidthDip,
        double workingHeightDip,
        double marginDip = 24)
    {
        double maxWidth = Math.Floor(workingWidthDip);
        double maxHeight = Math.Floor(workingHeightDip);
        if (maxWidth <= 0 || maxHeight <= 0)
            return (currentWidth, currentHeight, minWidth, minHeight);

        double effectiveMinWidth = Math.Min(minWidth, maxWidth);
        double effectiveMinHeight = Math.Min(minHeight, maxHeight);

        double preferredMaxWidth = Math.Max(effectiveMinWidth, maxWidth - marginDip);
        double preferredMaxHeight = Math.Max(effectiveMinHeight, maxHeight - marginDip);

        double safeCurrentWidth = double.IsNaN(currentWidth) || currentWidth <= 0 ? 1280 : currentWidth;
        double safeCurrentHeight = double.IsNaN(currentHeight) || currentHeight <= 0 ? 780 : currentHeight;

        double adaptedWidth = Math.Clamp(safeCurrentWidth, effectiveMinWidth, preferredMaxWidth);
        double adaptedHeight = Math.Clamp(safeCurrentHeight, effectiveMinHeight, preferredMaxHeight);

        return (adaptedWidth, adaptedHeight, effectiveMinWidth, effectiveMinHeight);
    }

    internal bool ApplyWorkingAreaBounds(double workingWidthDip, double workingHeightDip)
    {
        var (targetWidth, targetHeight, targetMinWidth, targetMinHeight) = ComputeAdaptedWindowBounds(
            Width, Height, MinWidth, MinHeight, workingWidthDip, workingHeightDip);

        bool changed = false;
        if (Math.Abs(MinWidth - targetMinWidth) > 0.5)
        {
            MinWidth = targetMinWidth;
            changed = true;
        }
        if (Math.Abs(MinHeight - targetMinHeight) > 0.5)
        {
            MinHeight = targetMinHeight;
            changed = true;
        }
        if (Math.Abs(Width - targetWidth) > 0.5)
        {
            Width = targetWidth;
            changed = true;
        }
        if (Math.Abs(Height - targetHeight) > 0.5)
        {
            Height = targetHeight;
            changed = true;
        }
        return changed;
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        Activated -= OnMainWindowActivated;
        _lastPageVmInstance = null;
        try { _observedVm?.CurrentEditInstanceVm?.FlushSettings(syncToDisk: true); } catch { }
        try { _observedVm?.FlushPendingConfigSave(syncToDisk: true); } catch { }
        try { _observedVm?.RequestSnowFlush(); } catch { }
        if (_observedVm != null)
        {
            var closing = _observedVm;
            _observedVm = null;
            try
            {
                closing.PropertyChanged -= OnMainVmPropertyChanged;
                closing.VisualPatchService.ClearMountedScreens();
                closing.RegisterMainWindowService(null);
                closing.AttachSnowOcclusionProbe(null);
            }
            finally { closing.Dispose(); }
        }
    }

    private void MountStaticScreens(MainWindowViewModel vm)
    {
        if (SidebarHost != null && SidebarView != null)
            vm.VisualPatchService.MountScreen(SidebarHost, LauncherScreenId.Sidebar, SidebarView, vm);
        if (ProfilesPane != null && ProfilesViewControl != null)
            vm.VisualPatchService.MountScreen(ProfilesPane, LauncherScreenId.Profiles, ProfilesViewControl, vm);
        if (BottomBarHost != null && BottomLaunchBarView != null)
            vm.VisualPatchService.MountScreen(BottomBarHost, LauncherScreenId.BottomLaunchBar, BottomLaunchBarView, vm);
        if (PluginPagePane != null && PluginPageScrollViewer != null)
            vm.VisualPatchService.MountScreen(PluginPagePane, LauncherScreenId.PluginPage, PluginPageScrollViewer, vm);
    }

    internal static bool HasVisibleModalOverlay(Control? host)
    {
        if (host == null || !host.IsVisible) return false;
        return ContainsVisibleModal(host);
    }

    private static bool ContainsVisibleModal(Visual parent)
    {
        // LayoutUpdated also fires on every scroll step. Skip entire hidden dialogs.
        foreach (var child in parent.GetVisualChildren())
        {
            if (!child.IsEffectivelyVisible) continue;
            if (child is Border border && ZenithMotion.GetModalOpen(border)) return true;
            if (ContainsVisibleModal(child)) return true;
        }
        return false;
    }

    private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainWindowViewModel vm) return;
        if (e.PropertyName == nameof(MainWindowViewModel.IsSetupOpen) && !vm.IsSetupOpen)
            BrandMark.FindAncestorOfType<Button>()?.Focus();
        if (e.PropertyName == nameof(MainWindowViewModel.IsLaunchBarVisible) && _launchBarVisible != vm.IsLaunchBarVisible)
        {
            _launchBarVisible = vm.IsLaunchBarVisible;
            ZenithMotion.AnimateSlidePanel(BottomBarHost, _launchBarVisible, slideX: 0,
                slideY: BottomBarHost.Height, enterMs: 240, exitMs: 180);
        }
        if (e.PropertyName is nameof(MainWindowViewModel.CurrentPage)
            or nameof(MainWindowViewModel.CurrentEditInstanceVm)
            or nameof(MainWindowViewModel.CurrentServerManagerVm)
            or nameof(MainWindowViewModel.CreateProfileVm))
        {
            SyncSecondaryPanes(vm);
        }
    }

    private void SyncSecondaryPanes(MainWindowViewModel vm)
    {
        var page = vm.CurrentPage;

        var patches = vm.VisualPatchService;
        SyncPane<Pages.ModpacksView>(ModpacksPane, LauncherScreenId.Modpacks, page == LauncherNavPage.Modpacks, explicitDataContext: null, hasExplicitDc: false, patches);
        SyncPane<EditInstanceView>(EditInstancePane, LauncherScreenId.EditInstance, page == LauncherNavPage.EditInstance, vm.CurrentEditInstanceVm, hasExplicitDc: true, patches);
        SyncPane<LauncherSettingsView>(SettingsPane, LauncherScreenId.Settings, page == LauncherNavPage.Settings, vm.LauncherSettingsVm, hasExplicitDc: true, patches);
        SyncPane<ServerManagerView>(ServerManagerPane, LauncherScreenId.ServerManager, page == LauncherNavPage.ServerManager, vm.CurrentServerManagerVm, hasExplicitDc: true, patches);
        SyncPane<AccountsView>(AccountsPane, LauncherScreenId.Accounts, page == LauncherNavPage.Accounts, vm.AccountsVm, hasExplicitDc: true, patches);
        SyncPane<CreateProfileView>(CreateProfilePane, LauncherScreenId.CreateProfile, page == LauncherNavPage.CreateProfile, vm.CreateProfileVm, hasExplicitDc: true, patches);

        object? activeSubVm = GetPageSubVm(vm, page);
        if (_isPageMotionReady && _lastAnimatedPage == page && !ReferenceEquals(_lastPageVmInstance, activeSubVm))
        {
            var pane = GetPaneForPage(page);
            if (pane != null && pane.IsVisible)
            {
                AnimatePagePane(pane, vm);
            }
        }

        _lastAnimatedPage = page;
        _lastPageVmInstance = activeSubVm;
    }

    private void OnPagePanePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Visual.IsVisibleProperty || sender is not Control pane)
            return;

        if (e.GetNewValue<bool>())
        {
            if (_isPageMotionReady && _observedVm != null)
            {
                _lastAnimatedPage = _observedVm.CurrentPage;
                _lastPageVmInstance = GetPageSubVm(_observedVm, _observedVm.CurrentPage);
                AnimatePagePane(pane, _observedVm);
            }
        }
        else
        {
            ZenithMotion.CancelControl(pane);
        }
    }

    private static object? GetPageSubVm(MainWindowViewModel vm, LauncherNavPage page) => page switch
    {
        LauncherNavPage.EditInstance => vm.CurrentEditInstanceVm,
        LauncherNavPage.ServerManager => vm.CurrentServerManagerVm,
        LauncherNavPage.CreateProfile => vm.CreateProfileVm,
        _ => null
    };

    private Control? GetPaneForPage(LauncherNavPage page) => page switch
    {
        LauncherNavPage.Profiles => ProfilesPane,
        LauncherNavPage.Modpacks => ModpacksPane,
        LauncherNavPage.EditInstance => EditInstancePane,
        LauncherNavPage.Settings => SettingsPane,
        LauncherNavPage.ServerManager => ServerManagerPane,
        LauncherNavPage.Accounts => AccountsPane,
        LauncherNavPage.CreateProfile => CreateProfilePane,
        LauncherNavPage.PluginPage => PluginPagePane,
        _ => null
    };

    private static void AnimatePagePane(Control? target, MainWindowViewModel vm)
    {
        if (target == null) return;

        switch (vm.Navigation.LastNavigationKind)
        {
            case NavTransitionKind.HistoryBack:
                ZenithMotion.AnimateEntrance(target, offsetX: -46, offsetY: 0, startScale: 0.98, startOpacity: 0.0, durationMs: 280);
                break;
            case NavTransitionKind.HistoryForward:
                ZenithMotion.AnimateEntrance(target, offsetX: 46, offsetY: 0, startScale: 0.98, startOpacity: 0.0, durationMs: 280);
                break;
            case NavTransitionKind.DrillIn:
                ZenithMotion.AnimateEntrance(target, offsetX: 46, offsetY: 0, startScale: 0.975, startOpacity: 0.0, durationMs: 295);
                break;
            case NavTransitionKind.DrillOut:
                ZenithMotion.AnimateEntrance(target, offsetX: -38, offsetY: 0, startScale: 0.985, startOpacity: 0.0, durationMs: 265);
                break;
            default:
                // Centered depth-bloom emergence for top-level sidebar destinations (zero vertical jitter).
                ZenithMotion.AnimateEntrance(target, offsetX: 0, offsetY: 0, startScale: 0.96, startOpacity: 0.0, durationMs: 275);
                break;
        }
    }

    private static bool SyncPane<TView>(
        Panel? pane,
        LauncherScreenId screenId,
        bool active,
        object? explicitDataContext,
        bool hasExplicitDc,
        PluginVisualPatchService? patchService = null)
        where TView : Control, new()
    {
        if (pane == null) return false;

        if (!active || (hasExplicitDc && explicitDataContext == null))
        {
            if (pane.Children.Count > 0)
            {
                patchService?.UnmountScreen(screenId);
                if (hasExplicitDc)
                {
                    foreach (var child in pane.Children)
                        child.DataContext = null;
                }
                pane.Children.Clear();
                return true;
            }
            return false;
        }

        if (pane.Children.Count == 0)
        {
            var view = new TView();
            if (hasExplicitDc)
                view.DataContext = explicitDataContext;

            if (patchService != null)
                patchService.MountScreen(pane, screenId, view, hasExplicitDc ? explicitDataContext : pane.DataContext);
            else
                pane.Children.Add(view);
        }
        else if (hasExplicitDc)
        {
            if (patchService == null || !patchService.UpdateMountedDataContext(screenId, explicitDataContext))
            {
                if (!ReferenceEquals(pane.Children[0].DataContext, explicitDataContext))
                    pane.Children[0].DataContext = explicitDataContext;
            }
        }
        return false;
    }


    private void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

        private void OnMinimizeButtonClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeButtonClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateMaximizeIcon();
    }

    private bool _isExplicitExit;

    public void ForceClose()
    {
        _isExplicitExit = true;
        Close();
    }

    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        try { _observedVm?.CurrentEditInstanceVm?.FlushSettings(syncToDisk: true); } catch { }
        try { _observedVm?.FlushPendingConfigSave(syncToDisk: true); } catch { }
        try { _observedVm?.RequestSnowFlush(); } catch { }
        if (!_isExplicitExit && e.CloseReason != WindowCloseReason.ApplicationShutdown)
        {
            try
            {
                var cfg = LauncherConfigData.Load();
                if (cfg.MinimizeToTrayOnClose)
                {
                    e.Cancel = true;
                    Hide();
                    return;
                }
            }
            catch { }
        }
        base.OnClosing(e);
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void UpdateMaximizeIcon() => UpdateWindowChromeState();

    private void UpdateWindowChromeState()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        var icon = this.FindControl<PathIcon>("MaximizeButtonIcon");
        if (icon != null)
        {
            icon.Data = isMaximized
                ? StreamGeometry.Parse("M4 8H8V4H20V16H16V20H4V8ZM6 10V18H14V10H6ZM16 14H18V6H10V8H16V14Z")
                : StreamGeometry.Parse("M4 4h16v16H4V4zm2 2v12h12V6H6z");
        }

        var rootBorder = this.FindControl<Border>("WindowRootBorder");
        if (rootBorder != null)
        {
            rootBorder.CornerRadius = isMaximized ? new CornerRadius(0) : new CornerRadius(12);
        }

        var chromeBorder = this.FindControl<Border>("WindowChromeBorder");
        if (chromeBorder != null)
        {
            chromeBorder.CornerRadius = isMaximized ? new CornerRadius(0) : new CornerRadius(12);
            chromeBorder.BorderThickness = isMaximized ? new Thickness(0) : new Thickness(1);
        }

        var closeBtn = this.FindControl<Button>("CloseWindowBtn");
        if (closeBtn != null)
        {
            closeBtn.CornerRadius = isMaximized ? new CornerRadius(0) : new CornerRadius(0, 11, 0, 0);
        }
    }

private void OnTopBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateMaximizeIcon();
    }



    internal static bool IsLaunchKey(KeyEventArgs e, IInputElement? focus, Window window) =>
        !e.Handled && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Space or Key.Enter &&
        (focus == null || ReferenceEquals(focus, window)) &&
        (e.Source == null || ReferenceEquals(e.Source, window));

    private void OnLaunchShortcut(object? sender, KeyEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsSetupOpen: true }) return;
        if (!e.Handled && IsActive && e.KeyModifiers != KeyModifiers.None && DataContext is MainWindowViewModel shell &&
            !shell.IsPluginTrustModalOpen && FocusManager?.GetFocusedElement() is not TextBox &&
            shell.PluginServices.Exchange.TryHotkey(e))
        {
            e.Handled = true;
            return;
        }
        // Bubble only: descendants keep ownership of keyboard activation, even if focus moved on keydown.
        if (!IsLaunchKey(e, FocusManager?.GetFocusedElement(), this) || !IsActive ||
            DataContext is not MainWindowViewModel vm || !vm.IsProfilesView || !vm.CanLaunch ||
            vm.SelectedInstance == null || vm.IsConsoleDialogOpen || vm.HasPluginOverlays ||
            vm.IsRightSidebarOpen || vm.IsVersionPickerOpen || vm.IsSwitchAccountsMenuOpen ||
            vm.IsCloneDialogOpen || vm.IsInfoDialogOpen || vm.IsUpdateOpen || vm.PluginModals.IsOpen ||
            HasVisibleModalOverlay(ModalsHost) || HasVisibleModalOverlay(ConsoleDrawer)) return;

        if (this.GetLogicalDescendants().Any(node => node is Popup { IsOpen: true } or
            Control { ContextMenu.IsOpen: true } or Control { ContextFlyout.IsOpen: true } or
            Button { Flyout.IsOpen: true } or ComboBox { IsDropDownOpen: true })) return;

        vm.LaunchOrCancelCommand.Execute(null);
        e.Handled = true;
    }

    private void OnLinkTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            Services.Catalog.CatalogDownloadHelper.OpenUrlExternal(url, "Failed to open link");
        }
    }


}
