using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public enum ParticleKind
{
    Off = 0,
    Snow = 1,
    Leaves = 2,
    Sakura = 3,
    Custom = 4
}

/// <summary>
/// Render-thread ambient particle layer powered by Avalonia 12 CompositionCustomVisualHandler.
/// Loads crisp Minecraft pixel-art sprites from local client JAR caches for the active mode only,
/// renders with SKFilterMode.Nearest and SKColorFilter tinting, uses zero per-frame allocations,
/// and disposes textures immediately when disabled or hidden.
/// Includes an optional Beta snow physics &amp; 1D heightmap drift accumulation system.
/// </summary>
public partial class ParticleOverlayControl : Control
{
    public const int MaxParticles = 160;
    public const int MaxDynamicSnowflakes = 320;
    private const int TotalParticleSlots = MaxParticles + MaxDynamicSnowflakes;

    public static readonly StyledProperty<string> ParticleTypeProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, string>(nameof(ParticleType), "Off");

    public static readonly StyledProperty<string> LeafPaletteProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, string>(nameof(LeafPalette), "Autumn");

    public static readonly StyledProperty<string> CustomImagePathProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, string>(nameof(CustomImagePath), string.Empty);

    public static readonly StyledProperty<int> ParticleCountProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, int>(nameof(ParticleCount), 45);

    public static readonly StyledProperty<double> ParticleSpeedProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(ParticleSpeed), 1.0);

    public static readonly StyledProperty<double> ParticleWindProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(ParticleWind), 0.25);

    public static readonly StyledProperty<double> ParticleSizeProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(ParticleSize), 1.0);

    public static readonly StyledProperty<double> ParticleOpacityProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(ParticleOpacity), 0.65);

    public static readonly StyledProperty<bool> SnowPhysicsEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowPhysicsEnabled), false);

    public static readonly StyledProperty<bool> WeatherSnowEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(WeatherSnowEnabled), true);

    public static readonly StyledProperty<bool> WeatherLeavesEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(WeatherLeavesEnabled), true);

    public static readonly StyledProperty<bool> WeatherSakuraEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(WeatherSakuraEnabled), true);

    public static readonly StyledProperty<bool> SnowBottomAccumulationEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowBottomAccumulationEnabled), false);
    public static readonly StyledProperty<bool> SnowEvenSettlingEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowEvenSettlingEnabled), false);

    public static readonly StyledProperty<bool> SnowCursorInteractionEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowCursorInteractionEnabled), true);

    public static readonly StyledProperty<bool> SnowCursorWakeEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowCursorWakeEnabled), true);

    public static readonly StyledProperty<bool> SnowHoverPopEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowHoverPopEnabled), true);

    public static readonly StyledProperty<bool> SnowPersistenceEnabledProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(SnowPersistenceEnabled), true);

    public static readonly StyledProperty<double> SnowAccumulationRateProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(SnowAccumulationRate), 1.0);

    public static readonly StyledProperty<double> SnowMaxHeightProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, double>(nameof(SnowMaxHeight), ParticleVisualHandler.DefaultSnowMaxHeightPx);

    public static readonly StyledProperty<string> ActivePageKeyProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, string>(nameof(ActivePageKey), "Profiles");

    public static readonly StyledProperty<bool> IsModalOccludedProperty =
        AvaloniaProperty.Register<ParticleOverlayControl, bool>(nameof(IsModalOccluded), false);

    public string ParticleType
    {
        get => GetValue(ParticleTypeProperty);
        set => SetValue(ParticleTypeProperty, value);
    }

    public string LeafPalette
    {
        get => GetValue(LeafPaletteProperty);
        set => SetValue(LeafPaletteProperty, value);
    }

    public string CustomImagePath
    {
        get => GetValue(CustomImagePathProperty);
        set => SetValue(CustomImagePathProperty, value);
    }

    public int ParticleCount
    {
        get => GetValue(ParticleCountProperty);
        set => SetValue(ParticleCountProperty, value);
    }

    public double ParticleSpeed
    {
        get => GetValue(ParticleSpeedProperty);
        set => SetValue(ParticleSpeedProperty, value);
    }

    public double ParticleWind
    {
        get => GetValue(ParticleWindProperty);
        set => SetValue(ParticleWindProperty, value);
    }

    public double ParticleSize
    {
        get => GetValue(ParticleSizeProperty);
        set => SetValue(ParticleSizeProperty, value);
    }

    public double ParticleOpacity
    {
        get => GetValue(ParticleOpacityProperty);
        set => SetValue(ParticleOpacityProperty, value);
    }

    public bool SnowPhysicsEnabled
    {
        get => GetValue(SnowPhysicsEnabledProperty);
        set => SetValue(SnowPhysicsEnabledProperty, value);
    }

    public bool WeatherSnowEnabled
    {
        get => GetValue(WeatherSnowEnabledProperty);
        set => SetValue(WeatherSnowEnabledProperty, value);
    }

    public bool WeatherLeavesEnabled
    {
        get => GetValue(WeatherLeavesEnabledProperty);
        set => SetValue(WeatherLeavesEnabledProperty, value);
    }

    public bool WeatherSakuraEnabled
    {
        get => GetValue(WeatherSakuraEnabledProperty);
        set => SetValue(WeatherSakuraEnabledProperty, value);
    }

    public bool SnowBottomAccumulationEnabled
    {
        get => GetValue(SnowBottomAccumulationEnabledProperty);
        set => SetValue(SnowBottomAccumulationEnabledProperty, value);
    }
    public bool SnowEvenSettlingEnabled
    {
        get => GetValue(SnowEvenSettlingEnabledProperty);
        set => SetValue(SnowEvenSettlingEnabledProperty, value);
    }

    public bool SnowCursorInteractionEnabled
    {
        get => GetValue(SnowCursorInteractionEnabledProperty);
        set => SetValue(SnowCursorInteractionEnabledProperty, value);
    }

    public bool SnowCursorWakeEnabled
    {
        get => GetValue(SnowCursorWakeEnabledProperty);
        set => SetValue(SnowCursorWakeEnabledProperty, value);
    }

    public bool SnowHoverPopEnabled
    {
        get => GetValue(SnowHoverPopEnabledProperty);
        set => SetValue(SnowHoverPopEnabledProperty, value);
    }

    public bool SnowPersistenceEnabled
    {
        get => GetValue(SnowPersistenceEnabledProperty);
        set => SetValue(SnowPersistenceEnabledProperty, value);
    }

    public double SnowAccumulationRate
    {
        get => GetValue(SnowAccumulationRateProperty);
        set => SetValue(SnowAccumulationRateProperty, value);
    }

    public double SnowMaxHeight
    {
        get => GetValue(SnowMaxHeightProperty);
        set => SetValue(SnowMaxHeightProperty, value);
    }

    public string ActivePageKey
    {
        get => GetValue(ActivePageKeyProperty);
        set => SetValue(ActivePageKeyProperty, value);
    }

    public bool IsModalOccluded
    {
        get => GetValue(IsModalOccludedProperty);
        set => SetValue(IsModalOccludedProperty, value);
    }

    public bool IsSnowPhysicsActive
    {
        get
        {
            if (!SnowPhysicsEnabled) return false;
            return ParseKind(ParticleType) switch
            {
                ParticleKind.Snow => WeatherSnowEnabled,
                ParticleKind.Leaves => WeatherLeavesEnabled,
                ParticleKind.Sakura => WeatherSakuraEnabled,
                _ => false
            };
        }
    }

    private bool IsHoverPopActive => ParseKind(ParticleType) == ParticleKind.Snow && SnowHoverPopEnabled;

    private CompositionCustomVisual? _customVisual;
    private Window? _hostWindow;
    private string _loadedImagePath = string.Empty;
    private SKBitmap? _pendingCustomBitmap;
    private bool _customBitmapDirty;
    private ParticleKind _loadedSpriteKind = ParticleKind.Off;
    private int _spriteLoadGeneration;

    private bool _physicsHooksAttached;
    private bool _pointerHooksAttached;
    private bool _syncQueued;
    private bool _snowDataRequested;
    private long _contextSwitchTicks;
    private ISnowColliderService? _subscribedColliderService;
    private readonly List<PluginColliderSnapshot> _stagingSnapshots = [];
    private SharedPhysicsBridge _bridge = new();
    internal ISnowColliderService? ColliderService { get; set; }
    internal Func<bool>? HasModalOverlay { get; set; }

    public ParticleOverlayControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public void ClearSnowAccumulation()
    {
        WeatherAccumulationStore.AdvanceGeneration();
        _bridge.ResetLatestPersistence();
        _customVisual?.SendHandlerMessage(ClearSnowMsg.Instance);
        _ = Task.Run(WeatherAccumulationStore.ClearFile);
    }

    public void FlushSnowPersistence()
    {
        if (!SnowPersistenceEnabled)
            return;

        if (!IsSnowPhysicsActive && !_bridge.HasLatestPersistence())
            return;

        if (_customVisual != null)
        {
            using var signal = new ManualResetEventSlim(false);
            _customVisual.SendHandlerMessage(new FlushSnowMsg(signal));
            signal.Wait(80);
        }

        var (snapshot, generation) = _bridge.TakeLatestPersistenceCopyWithGeneration();
        if (snapshot != null)
        {
            WeatherAccumulationStore.SaveIfCurrent(snapshot, generation);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        var p = change.Property;
        if (p == CustomImagePathProperty
            || p == ParticleTypeProperty
            || p == SnowPhysicsEnabledProperty
            || p == SnowHoverPopEnabledProperty
            || p == WeatherSnowEnabledProperty
            || p == WeatherLeavesEnabledProperty
            || p == WeatherSakuraEnabledProperty)
        {
            if (p == ParticleTypeProperty) UpdateVisualLifetime();
            if (_customVisual == null) return;
            RefreshCustomBitmapCache();
            EnsureSpritesForCurrentKind();
            UpdatePhysicsHooks();
            PushStateToHandler();
        }
        else if (p == SnowPersistenceEnabledProperty)
        {
            if (_customVisual != null && SnowPersistenceEnabled && IsSnowPhysicsActive && !_snowDataRequested)
            {
                _snowDataRequested = true;
                LoadPersistedSnowAsync();
            }
            PushStateToHandler();
        }
        else if (p == LeafPaletteProperty
              || p == ParticleCountProperty
              || p == ParticleSpeedProperty
              || p == ParticleWindProperty
              || p == ParticleSizeProperty
              || p == ParticleOpacityProperty
              || p == SnowBottomAccumulationEnabledProperty
              || p == SnowEvenSettlingEnabledProperty
              || p == SnowCursorInteractionEnabledProperty
              || p == SnowCursorWakeEnabledProperty
              || p == SnowAccumulationRateProperty
              || p == SnowMaxHeightProperty
              || p == ActivePageKeyProperty
              || p == IsModalOccludedProperty)
        {
            if (p == ActivePageKeyProperty)
            {
                _contextSwitchTicks = Stopwatch.GetTimestamp();
                ScheduleColliderSync();
            }
            else if (p == IsModalOccludedProperty)
            {
                if (IsModalOccluded)
                    _bridge.ReleaseRightButton();
                ScheduleColliderSync();
            }
            PushStateToHandler();
        }
        else if (p == BoundsProperty)
        {
            if (_customVisual != null)
            {
                _customVisual.Size = new Vector(Bounds.Width, Bounds.Height);
                _customVisual.SendHandlerMessage(new ViewportSizeMsg((float)Bounds.Width, (float)Bounds.Height));
            }
            if (IsSnowPhysicsActive)
                ScheduleColliderSync();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateVisualLifetime();
        if (_customVisual == null) return;
        RefreshCustomBitmapCache();
        EnsureSpritesForCurrentKind();
        UpdatePhysicsHooks();
        PushStateToHandler();
    }

    private void UpdateVisualLifetime()
    {
        IsVisible = ParseKind(ParticleType) != ParticleKind.Off;
        if (!IsVisible)
        {
            ReleaseVisual();
            return;
        }
        if (_customVisual != null || !this.IsAttachedToVisualTree()) return;
        var elemVisual = ElementComposition.GetElementVisual(this);
        if (elemVisual != null)
        {
            AttachHostWindow();
            _customVisual = elemVisual.Compositor.CreateCustomVisual(new ParticleVisualHandler(_bridge));
            _customVisual.Size = new Vector(Bounds.Width, Bounds.Height);
            ElementComposition.SetElementChildVisual(this, _customVisual);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FlushSnowPersistence();
        ReleaseVisual();
        base.OnDetachedFromVisualTree(e);
    }

    private void ReleaseVisual()
    {
        if (_customVisual == null) return;
        DetachHostWindow();
        _spriteLoadGeneration++;
        _loadedSpriteKind = ParticleKind.Off;
        _snowDataRequested = false;

        _customVisual.SendHandlerMessage(ShutdownMsg.Instance);
        ElementComposition.SetElementChildVisual(this, null);
        _customVisual = null;
        _bridge = new();
        _stagingSnapshots.Clear();
        _stagingSnapshots.TrimExcess();
        DisposePendingBitmap();
        _loadedImagePath = string.Empty;
        _customBitmapDirty = false;
    }

    private void AttachHostWindow()
    {
        DetachHostWindow();
        if (TopLevel.GetTopLevel(this) is Window win)
        {
            _hostWindow = win;
            _hostWindow.PropertyChanged += OnHostWindowPropertyChanged;
            _hostWindow.Activated += OnHostWindowActivated;
            _hostWindow.Deactivated += OnHostWindowDeactivated;
        }
    }

    private void DetachHostWindow()
    {
        DetachAllHostHooks();
        if (_hostWindow != null)
        {
            _hostWindow.PropertyChanged -= OnHostWindowPropertyChanged;
            _hostWindow.Activated -= OnHostWindowActivated;
            _hostWindow.Deactivated -= OnHostWindowDeactivated;
            _hostWindow = null;
        }
    }

    private void OnHostWindowActivated(object? sender, EventArgs e)
    {
        _bridge.ResetCursorMotion(deactivate: false);
    }

    private void OnHostWindowDeactivated(object? sender, EventArgs e)
    {
        _bridge.ResetCursorMotion(deactivate: true);
    }

    private void OnHostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty)
        {
            PushPauseState();
        }
    }

    private void UpdatePhysicsHooks()
    {
        bool needPointer = (IsSnowPhysicsActive || IsHoverPopActive) && _hostWindow != null && _customVisual != null;
        if (needPointer)
        {
            if (!_pointerHooksAttached && _hostWindow != null)
            {
                _pointerHooksAttached = true;
                _hostWindow.AddHandler(PointerMovedEvent, OnHostPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
                _hostWindow.AddHandler(PointerExitedEvent, OnHostPointerExited, RoutingStrategies.Tunnel, handledEventsToo: true);
            }
        }
        else
        {
            DetachPointerHooks();
        }

        bool shouldAttach = IsSnowPhysicsActive && _hostWindow != null && _customVisual != null;
        if (shouldAttach)
        {
            if (!_physicsHooksAttached && _hostWindow != null)
            {
                _physicsHooksAttached = true;
                if (ColliderService != null)
                {
                    _subscribedColliderService = ColliderService;
                    _subscribedColliderService.IsCollectionActive = true;
                    _subscribedColliderService.LayoutDirty += OnColliderLayoutDirty;
                }
                _hostWindow.LayoutUpdated += OnHostWindowLayoutUpdated;
                _hostWindow.AddHandler(PointerPressedEvent, OnHostPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
                _hostWindow.AddHandler(PointerReleasedEvent, OnHostPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
            }

            if (!_snowDataRequested && SnowPersistenceEnabled)
            {
                _snowDataRequested = true;
                LoadPersistedSnowAsync();
            }

            ScheduleColliderSync();
        }
        else
        {
            DetachPhysicsHooks();
            if (!SnowPhysicsEnabled)
                _snowDataRequested = false;
        }
    }

    private void DetachPointerHooks()
    {
        if (!_pointerHooksAttached) return;
        _pointerHooksAttached = false;
        if (_hostWindow != null)
        {
            _hostWindow.RemoveHandler(PointerMovedEvent, OnHostPointerMoved);
            _hostWindow.RemoveHandler(PointerExitedEvent, OnHostPointerExited);
        }
        _bridge.ClearPointer();
    }

    private void DetachPhysicsHooks()
    {
        if (!_physicsHooksAttached) return;
        _physicsHooksAttached = false;
        if (_subscribedColliderService != null)
        {
            _subscribedColliderService.IsCollectionActive = false;
            _subscribedColliderService.LayoutDirty -= OnColliderLayoutDirty;
            _subscribedColliderService = null;
        }
        if (_hostWindow != null)
        {
            _hostWindow.LayoutUpdated -= OnHostWindowLayoutUpdated;
            _hostWindow.RemoveHandler(PointerPressedEvent, OnHostPointerPressed);
            _hostWindow.RemoveHandler(PointerReleasedEvent, OnHostPointerReleased);
        }
    }

    private void DetachAllHostHooks()
    {
        DetachPhysicsHooks();
        DetachPointerHooks();
    }

    private void LoadPersistedSnowAsync()
    {
        var visual = _customVisual;
        var loadGeneration = WeatherAccumulationStore.CurrentGeneration;
        _ = Task.Run(() =>
        {
            var data = WeatherAccumulationStore.Load();
            Dispatcher.UIThread.Post(() =>
            {
                if (_customVisual != null &&
                    _customVisual == visual &&
                    IsSnowPhysicsActive &&
                    SnowPersistenceEnabled &&
                    WeatherAccumulationStore.CurrentGeneration == loadGeneration)
                {
                    _customVisual.SendHandlerMessage(new LoadSnowMsg(data, loadGeneration));
                }
            });
        });
    }

    private void OnColliderLayoutDirty() => ScheduleColliderSync();

    private void OnHostWindowLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsSnowPhysicsActive) return;
        if (HasModalOverlay != null) IsModalOccluded = HasModalOverlay();
        ScheduleColliderSync();
    }

    private void ScheduleColliderSync()
    {
        if (_syncQueued || !IsSnowPhysicsActive || !this.IsAttachedToVisualTree())
            return;

        _syncQueued = true;
        Dispatcher.UIThread.Post(PerformColliderSync, DispatcherPriority.Render);
    }

    private void PerformColliderSync()
    {
        _syncQueued = false;
        if (!IsSnowPhysicsActive || !this.IsAttachedToVisualTree() || _customVisual == null)
            return;

        if (ColliderService != null)
            ColliderService.CollectSnapshots(this, _stagingSnapshots);
        else
            _stagingSnapshots.Clear();

        if (_contextSwitchTicks != 0)
        {
            double elapsedMs = Stopwatch.GetElapsedTime(_contextSwitchTicks).TotalMilliseconds;
            bool hasIncomingPageCollider = false;
            string? targetKey = ActivePageKey;
            for (int i = 0; i < _stagingSnapshots.Count; i++)
            {
                var snap = _stagingSnapshots[i];
                if (!snap.IsVisible || (snap.Right - snap.Left) < 8f || (snap.Bottom - snap.Top) < 8f)
                    continue;
                if (string.Equals(snap.PageKey, targetKey, StringComparison.Ordinal))
                {
                    hasIncomingPageCollider = true;
                    break;
                }
            }

            if (!hasIncomingPageCollider && elapsedMs < 90.0)
            {
                // Yield to layout instead of reposting at Render priority for up to 90 ms.
                _hostWindow?.RequestAnimationFrame(_ =>
                {
                    if (_contextSwitchTicks != 0) ScheduleColliderSync();
                });
                return;
            }

            _contextSwitchTicks = 0;
        }

        _bridge.PublishSnapshots(_stagingSnapshots);
    }

    private void OnHostPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsSnowPhysicsActive || IsModalOccluded) return;
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsRightButtonPressed)
        {
            _bridge.PublishPointer((float)pt.Position.X, (float)pt.Position.Y, active: true, rightButtonDown: true);
        }
    }

    private void OnHostPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsSnowPhysicsActive) return;
        var pt = e.GetCurrentPoint(this);
        _bridge.PublishPointer((float)pt.Position.X, (float)pt.Position.Y, active: true, rightButtonDown: pt.Properties.IsRightButtonPressed && !IsModalOccluded);
    }

    private void OnHostPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!IsSnowPhysicsActive && !IsHoverPopActive) return;
        var pt = e.GetCurrentPoint(this);
        bool rightButtonDown = IsSnowPhysicsActive && pt.Properties.IsRightButtonPressed && !IsModalOccluded;
        _bridge.PublishPointer((float)pt.Position.X, (float)pt.Position.Y, active: true, rightButtonDown: rightButtonDown);
    }

    private void OnHostPointerExited(object? sender, PointerEventArgs e)
    {
        _bridge.ClearPointer();
    }

    private bool IsHostPaused()
    {
        if (_hostWindow == null) return false;
        return !_hostWindow.IsVisible || _hostWindow.WindowState == WindowState.Minimized;
    }

    private void PushPauseState()
    {
        _customVisual?.SendHandlerMessage(new PauseMsg(IsHostPaused()));
    }

    private void EnsureSpritesForCurrentKind()
    {
        var kind = ParseKind(ParticleType);
        if (kind is ParticleKind.Off or ParticleKind.Custom)
        {
            _spriteLoadGeneration++;
            _loadedSpriteKind = ParticleKind.Off;
            return;
        }

        if (_customVisual == null || _loadedSpriteKind == kind)
            return;

        _loadedSpriteKind = kind;
        int gen = ++_spriteLoadGeneration;

        _ = Task.Run(() =>
        {
            if (_spriteLoadGeneration != gen)
                return;

            List<SKBitmap>? loaded = null;
            try
            {
                loaded = MinecraftParticleSpriteCache.LoadSpritesForMode(kind);
            }
            catch
            {
                loaded = null;
            }

            if (loaded == null || loaded.Count == 0)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (_spriteLoadGeneration != gen || _customVisual == null || ParseKind(ParticleType) != kind)
                {
                    DisposeBitmapList(loaded);
                    return;
                }

                _customVisual.SendHandlerMessage(new SpriteBatchMsg(kind, loaded.ToArray()));
            });
        });
    }

    private static void DisposeBitmapList(List<SKBitmap> list)
    {
        foreach (var b in list)
        {
            try { b.Dispose(); } catch { }
        }
    }

    private void RefreshCustomBitmapCache()
    {
        var kind = ParseKind(ParticleType);
        if (kind != ParticleKind.Custom)
        {
            if (!string.IsNullOrEmpty(_loadedImagePath) || _pendingCustomBitmap != null)
            {
                DisposePendingBitmap();
                _loadedImagePath = string.Empty;
                _customBitmapDirty = true;
            }
            return;
        }

        var path = (CustomImagePath ?? string.Empty).Trim();
        if (string.Equals(path, _loadedImagePath, StringComparison.OrdinalIgnoreCase) && !_customBitmapDirty)
            return;

        DisposePendingBitmap();
        _loadedImagePath = path;
        _customBitmapDirty = true;

        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            _pendingCustomBitmap = LoadScaledCustomBitmap(path);
        }
    }

    private void DisposePendingBitmap()
    {
        try { _pendingCustomBitmap?.Dispose(); } catch { }
        _pendingCustomBitmap = null;
    }

    private void PushStateToHandler()
    {
        if (_customVisual == null) return;

        var kind = ParseKind(ParticleType);
        SKBitmap? bitmapTransfer = null;
        bool hasBitmapUpdate = _customBitmapDirty;
        if (hasBitmapUpdate)
        {
            bitmapTransfer = _pendingCustomBitmap;
            _pendingCustomBitmap = null;
            _customBitmapDirty = false;
        }

        var msg = new ConfigMsg(
            kind,
            LeafPalette ?? "Autumn",
            Math.Clamp(ParticleCount, 0, MaxParticles),
            (float)Math.Clamp(ParticleSpeed, 0.2, 3.0),
            (float)Math.Clamp(ParticleWind, -2.0, 2.0),
            (float)Math.Clamp(ParticleSize, 0.3, 2.5),
            (float)Math.Clamp(ParticleOpacity, 0.05, 1.0),
            (float)Bounds.Width,
            (float)Bounds.Height,
            IsHostPaused(),
            IsSnowPhysicsActive,
            SnowBottomAccumulationEnabled,
            SnowEvenSettlingEnabled,
            SnowCursorInteractionEnabled,
            SnowCursorWakeEnabled,
            SnowHoverPopEnabled,
            SnowPersistenceEnabled,
            (float)Math.Clamp(SnowAccumulationRate, 0.3, 3.0),
            (float)Math.Clamp(SnowMaxHeight > 0 ? SnowMaxHeight : ParticleVisualHandler.DefaultSnowMaxHeightPx, 6.0, 48.0),
            ActivePageKey ?? "Profiles",
            IsModalOccluded,
            hasBitmapUpdate,
            bitmapTransfer);

        _customVisual.SendHandlerMessage(msg);
    }

    private static ParticleKind ParseKind(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "snow" => ParticleKind.Snow,
        "leaves" => ParticleKind.Leaves,
        "sakura" => ParticleKind.Sakura,
        "custom" => ParticleKind.Custom,
        _ => ParticleKind.Off
    };

    private static SKBitmap? LoadScaledCustomBitmap(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var decoded = Bitmap.DecodeToWidth(fs, 64, BitmapInterpolationMode.HighQuality);
            int w = decoded.PixelSize.Width;
            int h = decoded.PixelSize.Height;
            if (w <= 0 || h <= 0) return null;

            SKColorType colorType = decoded.Format == PixelFormats.Rgba8888
                ? SKColorType.Rgba8888
                : SKColorType.Bgra8888;
            SKAlphaType alphaType = decoded.AlphaFormat switch
            {
                AlphaFormat.Unpremul => SKAlphaType.Unpremul,
                AlphaFormat.Opaque => SKAlphaType.Opaque,
                _ => SKAlphaType.Premul
            };

            var info = new SKImageInfo(w, h, colorType, alphaType);
            var skBmp = new SKBitmap(info);
            try
            {
                decoded.CopyPixels(new PixelRect(0, 0, w, h), skBmp.GetPixels(), skBmp.ByteCount, skBmp.RowBytes);
                return skBmp;
            }
            catch
            {
                skBmp.Dispose();
                return null;
            }
        }
        catch
        {
            return null;
        }
    }
}
