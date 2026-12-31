using System;
using Avalonia.Controls;
using Avalonia.Threading;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

[ZenithPlugin(
    "background-particles",
    "Background Particles",
    "1.0.1",
    "MrGiperTroll",
    "Ambient Minecraft-style falling particles (Snow, Leaves, Sakura, Custom Image) with optional interactive drift physics.")]
public sealed class BackgroundParticlesPlugin : IZenithPlugin, ICustomSettingsViewPlugin
{
    public const string PluginId = "background-particles";
    private const string OverlaySlotId = "workspace-particles";

    private IPluginHost? _host;
    private ISnowColliderService? _colliderService;
    private ParticleSettings _settings = new();
    private ParticleOverlayControl? _overlay;
    private ParticleSettingsView? _settingsView;
    private bool _disposed;

    public void Initialize(IPluginHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        PluginLog.Attach(
            msg => host.LogInfo(PluginId, msg),
            msg => host.LogWarn(PluginId, msg));

        _colliderService = host.GetService<ISnowColliderService>();
        if (_colliderService != null && !string.IsNullOrWhiteSpace(_colliderService.AppDataDir))
            ParticlePaths.AppDataDirOverride = _colliderService.AppDataDir;

        _settings = ParticleSettings.LoadOrMigrate(host, PluginId);

        if (_colliderService != null)
        {
            _colliderService.ActivePageChanged += OnActivePageChanged;
            _colliderService.FlushRequested += OnFlushRequested;
        }

        host.RegisterOverlayControl(new PluginOverlayDescriptor
        {
            Id = OverlaySlotId,
            ZIndex = 0,
            IsHitTestVisible = false,
            WorkspaceOnly = true,
            Factory = CreateOverlayControl
        });
    }

    public Control? CreateSettingsView()
    {
        if (_disposed || _host == null) return null;
        _settingsView = new ParticleSettingsView(
            _settings,
            () => _host.CurrentLanguage,
            SaveAndApplySettings,
            ClearSnowAccumulation);
        return _settingsView;
    }

    public Task OnLanguageChangedAsync(string languageCode)
    {
        Dispatcher.UIThread.Post(() => _settingsView?.RefreshLanguage(languageCode));
        return Task.CompletedTask;
    }

    private Control CreateOverlayControl()
    {
        _overlay = new ParticleOverlayControl
        {
            ColliderService = _colliderService,
            HasModalOverlay = () => _colliderService?.IsModalOccluded ?? false,
            IsHitTestVisible = false
        };
        ApplySettingsToOverlay();
        return _overlay;
    }

    private void ApplySettingsToOverlay()
    {
        if (_overlay == null) return;
        _overlay.ParticleType = _settings.ParticleType;
        _overlay.LeafPalette = _settings.LeafPalette;
        _overlay.CustomImagePath = _settings.CustomImagePath;
        _overlay.ParticleCount = _settings.Count;
        _overlay.ParticleSpeed = _settings.Speed;
        _overlay.ParticleWind = _settings.Wind;
        _overlay.ParticleSize = _settings.Size;
        _overlay.ParticleOpacity = _settings.Opacity;
        _overlay.SnowPhysicsEnabled = _settings.SnowPhysicsEnabled;
        _overlay.WeatherSnowEnabled = _settings.WeatherSnowEnabled;
        _overlay.WeatherLeavesEnabled = _settings.WeatherLeavesEnabled;
        _overlay.WeatherSakuraEnabled = _settings.WeatherSakuraEnabled;
        _overlay.SnowBottomAccumulationEnabled = _settings.SnowBottomAccumulationEnabled;
        _overlay.SnowEvenSettlingEnabled = _settings.SnowEvenSettlingEnabled;
        _overlay.SnowCursorInteractionEnabled = _settings.SnowCursorInteractionEnabled;
        _overlay.SnowCursorWakeEnabled = _settings.SnowCursorWakeEnabled;
        _overlay.SnowHoverPopEnabled = _settings.SnowHoverPopEnabled;
        _overlay.SnowPersistenceEnabled = _settings.SnowPersistenceEnabled;
        _overlay.SnowAccumulationRate = _settings.SnowAccumulationRate;
        _overlay.SnowMaxHeight = _settings.SnowMaxHeight;
        _overlay.ActivePageKey = _colliderService?.ActivePageKey ?? "Profiles";
        _overlay.IsModalOccluded = _colliderService?.IsModalOccluded ?? false;
    }

    private void SaveAndApplySettings()
    {
        if (_disposed || _host == null) return;
        _settings.Save(_host, PluginId);
        Dispatcher.UIThread.Post(ApplySettingsToOverlay);
    }

    private void ClearSnowAccumulation()
    {
        Dispatcher.UIThread.Post(() => _overlay?.ClearSnowAccumulation());
    }

    private void OnActivePageChanged(string pageKey)
    {
        void Apply()
        {
            if (!_disposed && _overlay != null)
                _overlay.ActivePageKey = pageKey;
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void OnFlushRequested()
    {
        try { _overlay?.FlushSnowPersistence(); }
        catch (Exception ex) { PluginLog.Warn($"Flush failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _overlay?.FlushSnowPersistence(); } catch { }

        if (_colliderService != null)
        {
            _colliderService.ActivePageChanged -= OnActivePageChanged;
            _colliderService.FlushRequested -= OnFlushRequested;
            _colliderService.IsCollectionActive = false;
            _colliderService = null;
        }

        if (_overlay != null)
        {
            _overlay.ParticleType = "Off";
            _overlay.HasModalOverlay = null;
            _overlay.ColliderService = null;
            _overlay = null;
        }

        _settingsView = null;
        _host?.UnregisterUiSlot(OverlaySlotId);
        PluginLog.Attach(null, null);
        _host = null;
    }
}
