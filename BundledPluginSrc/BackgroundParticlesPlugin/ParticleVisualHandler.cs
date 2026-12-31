using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ParticleItem
    {
        public float X;
        public float Y;
        public float PrevY;
        public float Vx;
        public float Vy;
        public float SpeedScale;
        public float SizeScale;
        public float Phase;
        public float SwayFreq;
        public float SwayAmp;
        public float Angle;
        public float SpinRate;
        public uint LandingSeed;
        public DriftSurface? LandingTarget;
        public float AlphaScale;
        public float FadeRate;
        public float Cooldown;
        public float Mass;
        public byte PaletteIndex;
        public byte SpriteIndex;
        public bool IsDynamic;
        public bool IsChunk;
        public bool IsActive;
    }

    private const int MaxPixelPopShards = 512;

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPopShard
    {
        public float X;
        public float Y;
        public float Vx;
        public float Vy;
        public float SizePx;
        public float Life;
        public float MaxLife;
        public byte Shade;
        public bool IsActive;
    }

    internal sealed partial class ParticleVisualHandler : CompositionCustomVisualHandler
    {
        internal const float CellWidthPx = 4.0f;
        internal const float DefaultSnowMaxHeightPx = 24.0f;
        private const float LegacyDriftHeightPx = 11.0f;
        private const float PersistenceMaxHeightPx = 24.0f;
        private const float PersistenceMaxHeightV4Px = 38.0f;
        private const float MaxSlopePerCell = 1.65f;
        private const float AirwakeRadiusPx = 54.0f;
        private const float BrushRadiusPx = 11.0f;
        internal const float ClearBrushRadiusPx = 24.0f;
        internal const float BaseSnowDeposit = 3.25f;
        private const int CursorPixelSlots = 16;
        private const float CursorPixelMaxSnow = 3.2f;

        private static readonly float[] DepositKernel = [0.08f, 0.22f, 0.40f, 0.22f, 0.08f];
        private static readonly float[] CursorSlotOx =
        [
            0.4f, 1.35f, 2.3f, 3.25f, 4.2f, 5.15f, 6.1f, 7.05f, 8.0f, 8.95f, 9.9f, 10.85f,
            0.4f, 0.45f, 0.9f, 1.5f
        ];
        private static readonly float[] CursorSlotOy =
        [
            0.4f, 1.35f, 2.3f, 3.25f, 4.2f, 5.15f, 6.1f, 7.05f, 8.0f, 8.95f, 9.9f, 10.85f,
            2.6f, 5.1f, 7.8f, 10.4f
        ];

        private static readonly SKSamplingOptions NearestSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);
        private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

        private static readonly SKColor[] SnowColors =
        [
            new SKColor(255, 255, 255),
            new SKColor(246, 250, 255),
            new SKColor(255, 255, 255),
            new SKColor(240, 247, 255),
            new SKColor(255, 255, 255)
        ];

        private static readonly SKColor[] LeafSpringColors =
        [
            new SKColor(124, 212, 92),
            new SKColor(92, 186, 80),
            new SKColor(152, 224, 108),
            new SKColor(174, 232, 118),
            new SKColor(110, 198, 122)
        ];

        private static readonly SKColor[] LeafGoldenColors =
        [
            new SKColor(242, 190, 26),
            new SKColor(250, 168, 30),
            new SKColor(255, 214, 48),
            new SKColor(226, 134, 22),
            new SKColor(255, 230, 96)
        ];

        private static readonly SKColor[] LeafAutumnColors =
        [
            new SKColor(242, 100, 26),
            new SKColor(228, 52, 52),
            new SKColor(224, 130, 24),
            new SKColor(196, 94, 24),
            new SKColor(235, 48, 88)
        ];

        private static readonly SKColor[] LeafForestColors =
        [
            new SKColor(94, 188, 82),
            new SKColor(174, 212, 72),
            new SKColor(246, 170, 28),
            new SKColor(236, 100, 24),
            new SKColor(208, 46, 46)
        ];

        private readonly SharedPhysicsBridge _bridge;
        private readonly ParticleItem[] _items = new ParticleItem[TotalParticleSlots];
        private readonly PixelPopShard[] _popShards = new PixelPopShard[MaxPixelPopShards];
        private int _nextPopShard;
        private int _activePopShards;
        private readonly Random _rng = new(0x5EED42);

        private PluginColliderSnapshot[] _localSnapshots = new PluginColliderSnapshot[64];
        private int _localSnapshotCount;
        private int _lastSnapshotVersion = -1;

        private readonly Dictionary<string, Dictionary<string, DriftSurface>> _snowStore = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, DriftSurface>> _leavesStore = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, DriftSurface>> _sakuraStore = new(StringComparer.Ordinal);
        private readonly List<DriftSurface> _visibleSurfaces = new(64);
        private readonly List<DriftSurface> _prevVisibleSurfaces = new(64);

        private Dictionary<string, Dictionary<string, DriftSurface>> GetStoreForKind(ParticleKind kind) => kind switch
        {
            ParticleKind.Leaves => _leavesStore,
            ParticleKind.Sakura => _sakuraStore,
            _ => _snowStore
        };

        private Dictionary<string, Dictionary<string, DriftSurface>> ActiveDriftStore => GetStoreForKind(_kind);

        private static bool IsWeatherPhysicsKind(ParticleKind kind) =>
            kind is ParticleKind.Snow or ParticleKind.Leaves or ParticleKind.Sakura;

        private ParticleKind _kind = ParticleKind.Off;
        private ParticleKind _spriteKind = ParticleKind.Off;
        private string _leafPaletteKey = "autumn";
        private int _count;
        private float _speed = 1.0f;
        private float _wind = 0.25f;
        private float _size = 1.0f;
        private float _opacity = 0.65f;
        private float _width;
        private float _height;
        private bool _isRunning;
        private bool _isPaused;
        private bool _tickScheduled;
        private bool _seeded;
        private bool _snowPhysicsEnabled;
        private bool _snowBottomAccumulationEnabled;
        private bool _snowEvenSettlingEnabled;
        private bool _snowCursorInteractionEnabled = true;
        private bool _snowCursorWakeEnabled = true;
        private bool _snowHoverPopEnabled = true;
        private bool _snowPersistenceEnabled = true;
        private float _snowAccumulationRate = 1.0f;
        private float _snowMaxHeight = DefaultSnowMaxHeightPx;
        private bool _isModalOccluded;
        private bool _isRmbClearing;
        private string _activePageKey = "Profiles";
        private float _tabTransitionGraceSec;
        private long _lastTicks;
        private float _elapsedSec;

        // Cursor state (render-thread)
        private int _lastCursorVersion = -1;
        private bool _cursorActive;
        private float _cursorX;
        private float _cursorY;
        private float _prevCursorX;
        private float _prevCursorY;
        private float _cursorVx;
        private float _cursorVy;
        private float _prevCursorVx;
        private float _prevCursorVy;
        private float _cursorAccel;
        private float _cursorShakeEnergy;
        private bool _hasPrevCursor;
        private bool _suppressCursorStepThisFrame;
        private readonly float[] _cursorPixelSnow = new float[CursorPixelSlots];
        private float _cursorPixelMax;

        // Dynamic flake ring cursor
        private int _nextDynamicSlot = MaxParticles;

        // Persistence state
        private bool _persistenceDirty;
        private long _lastSaveTicks;
        private int _pendingSaveInFlight;
        private bool _relaxReversePass;
        private int _sessionSnowCapSeed = Random.Shared.Next(1, int.MaxValue);

        private SKPaint? _spritePaint;
        private SKPaint? _driftPaint;

        private SKImage? _snowPuffImage;
        private SKImage[]? _spriteImages;
        private SKBitmap[]? _spriteBitmaps;
        private SKColorFilter[]? _leafPaletteFilters;
        private SKBitmap? _customBitmap;
        private SKImage? _customImage;

        internal ParticleVisualHandler(SharedPhysicsBridge bridge)
        {
            _bridge = bridge;
            _lastSaveTicks = Stopwatch.GetTimestamp();
        }

        public override void OnMessage(object message)
        {
            switch (message)
            {
                case ConfigMsg cfg:
                    ApplyConfig(cfg);
                    break;
                case SpriteBatchMsg batch:
                    ApplySpriteBatch(batch);
                    break;
                case ViewportSizeMsg vp:
                    UpdateViewportSize(vp.Width, vp.Height);
                    break;
                case PauseMsg p:
                    _isPaused = p.Paused;
                    if (_isRunning && !_isPaused)
                        EnsureAnimationScheduled();
                    break;
                case LoadSnowMsg load:
                    if (load.Generation == WeatherAccumulationStore.CurrentGeneration)
                        ApplyLoadedSnowData(load.Data);
                    break;
                case ClearSnowMsg:
                    ClearAllDrifts();
                    break;
                case FlushSnowMsg flush:
                    FlushPersistenceNow(syncToDisk: false);
                    try { flush.Signal?.Set(); } catch { }
                    break;
                case ShutdownMsg:
                    FlushPersistenceNow(syncToDisk: true);
                    _isRunning = false;
                    _tickScheduled = false;
                    ReleaseAllSnowPhysicsMemory();
                    ReleaseRenderResources();
                    break;
            }
        }

        private void ApplyConfig(ConfigMsg cfg)
        {
            if (cfg.HasBitmapUpdate)
            {
                ReleaseCustomImageOnly();
                _customBitmap = cfg.CustomBitmap;
                if (_customBitmap != null)
                {
                    _customImage = SKImage.FromBitmap(_customBitmap);
                }
            }

            if (cfg.Width > 0 && cfg.Height > 0)
            {
                _width = cfg.Width;
                _height = cfg.Height;
            }

            bool kindChanged = _kind != cfg.Kind;
            bool wasPhysicsActive = _snowPhysicsEnabled && IsWeatherPhysicsKind(_kind);
            bool nowPhysicsActive = cfg.SnowPhysicsEnabled && IsWeatherPhysicsKind(cfg.Kind);

            if (wasPhysicsActive && !nowPhysicsActive)
            {
                if (_snowPersistenceEnabled)
                    TriggerBackgroundPersistenceSave(Stopwatch.GetTimestamp());
                ReleaseActiveVisibleState(releaseStores: !cfg.SnowPhysicsEnabled);
            }
            else if (kindChanged && nowPhysicsActive)
            {
                ReleaseActiveVisibleState(releaseStores: false);
            }

            _kind = cfg.Kind;
            _count = Math.Clamp(cfg.Count, 0, MaxParticles);
            _speed = cfg.Speed;
            _wind = cfg.Wind;
            bool leafSizeChanged = MathF.Abs(_size - cfg.Size) > 0.01f;
            _size = cfg.Size;
            _opacity = cfg.Opacity;
            _isPaused = cfg.Paused;
            _snowPhysicsEnabled = cfg.SnowPhysicsEnabled;
            _snowBottomAccumulationEnabled = cfg.SnowBottomAccumulationEnabled;
            if (_snowEvenSettlingEnabled != cfg.SnowEvenSettlingEnabled || kindChanged ||
                wasPhysicsActive != nowPhysicsActive || _activePageKey != cfg.ActivePageKey)
            {
                for (int i = 0; i < MaxParticles; i++)
                    _items[i].LandingTarget = null;
            }
            _snowEvenSettlingEnabled = cfg.SnowEvenSettlingEnabled;
            if (!DepthLayersActive)
                ReleaseDepthOcclusion();
            _snowCursorInteractionEnabled = cfg.SnowCursorInteractionEnabled;
            _snowCursorWakeEnabled = cfg.SnowCursorWakeEnabled;
            _snowHoverPopEnabled = cfg.SnowHoverPopEnabled;
            _snowPersistenceEnabled = cfg.SnowPersistenceEnabled;
            _snowAccumulationRate = Math.Clamp(cfg.SnowAccumulationRate, 0.3f, 3.0f);
            float nextSnowMaxHeight = Math.Clamp(cfg.SnowMaxHeight > 0 ? cfg.SnowMaxHeight : DefaultSnowMaxHeightPx, 6.0f, 48.0f);
            bool driftHeightChanged = MathF.Abs(_snowMaxHeight - nextSnowMaxHeight) > 0.05f;
            if (driftHeightChanged)
            {
                _snowMaxHeight = nextSnowMaxHeight;
                foreach (var pageDict in _snowStore.Values)
                {
                    foreach (var s in pageDict.Values)
                    {
                        s.TargetMaxHeightPx = _snowMaxHeight;
                        if (s.CellCount > 0)
                        {
                            EnsureHeightCapsAllocated(s);
                            if (s.Heights != null && s.MaxHeight > 0.25f)
                                s.NeedsRelaxation = true;
                        }
                    }
                }
                _persistenceDirty = true;
            }
            if (leafSizeChanged || driftHeightChanged)
            {
                foreach (var page in _leavesStore.Values)
                    foreach (var surface in page.Values) surface.LeafLayoutDirty = true;
                foreach (var page in _sakuraStore.Values)
                    foreach (var surface in page.Values) surface.LeafLayoutDirty = true;
            }
            if (!string.Equals(_activePageKey, cfg.ActivePageKey, StringComparison.Ordinal))
            {
                _tabTransitionGraceSec = 0.42f;
                // Config and the collider bridge can arrive in either order.
                _lastSnapshotVersion = -1;
                _depthOcclusionDirty = true;
            }
            _activePageKey = cfg.ActivePageKey;
            _isModalOccluded = cfg.IsModalOccluded;
            if (_isModalOccluded)
            {
                _isRmbClearing = false;
            }

            if ((!_snowCursorInteractionEnabled || !_snowCursorWakeEnabled) && _cursorPixelMax > 0f)
            {
                Array.Clear(_cursorPixelSnow);
                _cursorPixelMax = 0f;
            }
            if (!_snowHoverPopEnabled || _kind != ParticleKind.Snow)
            {
                if (_activePopShards > 0)
                {
                    Array.Clear(_popShards);
                    _activePopShards = 0;
                }
            }

            string normalizedPalette = (cfg.LeafPalette ?? "Autumn").Trim().ToLowerInvariant();
            if (kindChanged && _spriteKind != _kind)
            {
                ReleaseEffectSpritesOnly();
            }

            if (_kind == ParticleKind.Leaves)
            {
                if (_leafPaletteFilters == null || !string.Equals(_leafPaletteKey, normalizedPalette, StringComparison.Ordinal))
                {
                    _leafPaletteKey = normalizedPalette;
                    RebuildLeafPaletteFilters(ResolveLeafColors(normalizedPalette));
                }
            }
            else if (_leafPaletteFilters != null)
            {
                DisposeLeafFilters();
            }

            if (_kind == ParticleKind.Off || _count <= 0)
            {
                _isRunning = false;
                _tickScheduled = false;
                ReleaseRenderResources();
                Invalidate();
                return;
            }

            EnsurePaint();
            if (!_seeded || kindChanged)
            {
                SeedAllParticles();
            }

            _isRunning = true;
            if (!_isPaused)
                EnsureAnimationScheduled();
            Invalidate();
        }

        private void ApplySpriteBatch(SpriteBatchMsg batch)
        {
            if (batch.Kind != _kind)
            {
                foreach (var b in batch.Bitmaps)
                {
                    try { b.Dispose(); } catch { }
                }
                return;
            }

            ReleaseEffectSpritesOnly();
            _spriteKind = batch.Kind;
            _spriteBitmaps = batch.Bitmaps;
            _spriteImages = new SKImage[batch.Bitmaps.Length];
            for (int i = 0; i < batch.Bitmaps.Length; i++)
            {
                _spriteImages[i] = SKImage.FromBitmap(batch.Bitmaps[i]);
            }

            Invalidate();
        }

        private void UpdateViewportSize(float w, float h)
        {
            if (w <= 0 || h <= 0) return;
            float prevW = _width;
            float prevH = _height;
            _width = w;
            _height = h;

            if (!_seeded && _kind != ParticleKind.Off && _count > 0)
            {
                SeedAllParticles();
            }
            else if (prevW > 0 && prevH > 0)
            {
                float sx = w / prevW;
                float sy = h / prevH;
                for (int i = 0; i < TotalParticleSlots; i++)
                {
                    if (!_items[i].IsActive && i >= MaxParticles) continue;
                    _items[i].X *= sx;
                    _items[i].Y *= sy;
                    _items[i].PrevY *= sy;
                }
            }
        }

        private void EnsureAnimationScheduled()
        {
            if (!_isRunning || _isPaused || _tickScheduled) return;
            _tickScheduled = true;
            _lastTicks = Stopwatch.GetTimestamp();
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnAnimationFrameUpdate()
        {
            _tickScheduled = false;
            if (!_isRunning || _isPaused || _count <= 0)
                return;

            long now = Stopwatch.GetTimestamp();
            double dtRaw = Stopwatch.GetElapsedTime(_lastTicks, now).TotalSeconds;
            _lastTicks = now;

            float dt = (float)Math.Clamp(dtRaw, 0.001, 0.05);
            _elapsedSec += dt;

            if (_width > 0 && _height > 0)
            {
                if (_snowPhysicsEnabled && IsWeatherPhysicsKind(_kind))
                {
                    StepSnowWithPhysics(dt, now);
                }
                else
                {
                    StepParticlesSimple(dt);
                }
                Invalidate();
            }

            _tickScheduled = true;
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            if (!_isRunning || _isPaused || _count <= 0 || _width <= 0 || _height <= 0)
                return;

            if (drawingContext.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature leaseFeature)
                return;

            using var lease = leaseFeature.Lease();
            var canvas = lease?.SkCanvas;
            if (canvas == null) return;

            EnsurePaint();
            if (_spritePaint == null) return;

            var sprites = _spriteImages;
            bool depth = DepthLayersActive && sprites is { Length: > 0 } && _spriteKind == _kind;
            if (depth && sprites != null)
                RenderRearSprites(canvas, sprites);

            if (_snowPhysicsEnabled && !_isModalOccluded && IsWeatherPhysicsKind(_kind))
            {
                if (_kind == ParticleKind.Snow)
                {
                    RenderSnowDrifts(canvas);
                    RenderCursorSnowCap(canvas);
                }
                else if (_spriteImages is { Length: > 0 } && _spriteKind == _kind)
                {
                    RenderLeafOrSakuraPiles(canvas, _spriteImages);
                }
            }

            if (_kind == ParticleKind.Custom)
            {
                RenderCustomImages(canvas);
            }
            else if (_spriteImages is { Length: > 0 } && _spriteKind == _kind)
            {
                RenderMinecraftSprites(canvas, _spriteImages, depth ? DepthPass.Front : DepthPass.All);
            }

            if (_kind == ParticleKind.Snow && _snowPhysicsEnabled && !_isModalOccluded)
            {
                RenderSnowChunks(canvas);
            }

            if (_kind == ParticleKind.Snow && _snowHoverPopEnabled && _activePopShards > 0 && !_isModalOccluded)
            {
                RenderSnowPixelPops(canvas);
            }
        }

        private void SeedAllParticles()
        {
            float w = _width > 0 ? _width : 1280f;
            float h = _height > 0 ? _height : 780f;

            for (int i = 0; i < MaxParticles; i++)
            {
                ref var p = ref _items[i];
                p.X = (float)_rng.NextDouble() * w;
                p.Y = (float)_rng.NextDouble() * h;
                p.PrevY = p.Y;
                p.Vx = 0f;
                p.Vy = 0f;
                p.SpeedScale = 0.65f + (float)_rng.NextDouble() * 0.7f;
                p.SizeScale = 0.70f + (float)_rng.NextDouble() * 0.65f;
                p.Phase = (float)(_rng.NextDouble() * Math.PI * 2.0);
                p.LandingSeed = BitConverter.SingleToUInt32Bits(p.Phase);
                p.LandingTarget = null;
                p.SwayFreq = 0.8f + (float)_rng.NextDouble() * 1.4f;
                p.SwayAmp = 12.0f + (float)_rng.NextDouble() * 22.0f;
                p.Angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
                p.SpinRate = (float)((_rng.NextDouble() - 0.5) * 1.6);
                p.AlphaScale = 0.55f + (float)_rng.NextDouble() * 0.45f;
                p.Cooldown = 0f;
                p.Mass = 1.0f;
                p.PaletteIndex = (byte)_rng.Next(0, 5);
                p.SpriteIndex = (byte)_rng.Next(0, 12);
                p.IsDynamic = false;
                p.IsActive = true;
            }

            for (int i = MaxParticles; i < TotalParticleSlots; i++)
            {
                _items[i].IsActive = false;
                _items[i].IsDynamic = true;
            }

            _seeded = true;
        }

        private static SKColor[] ResolveLeafColors(string paletteKey) => paletteKey switch
        {
            "spring" => LeafSpringColors,
            "golden" => LeafGoldenColors,
            "forest" => LeafForestColors,
            _ => LeafAutumnColors
        };

        private void RebuildLeafPaletteFilters(SKColor[] colors)
        {
            DisposeLeafFilters();
            _leafPaletteFilters = new SKColorFilter[colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                _leafPaletteFilters[i] = SKColorFilter.CreateBlendMode(colors[i], SKBlendMode.Modulate);
            }
        }

        private void DisposeLeafFilters()
        {
            if (_leafPaletteFilters == null) return;
            foreach (var f in _leafPaletteFilters)
            {
                try { f?.Dispose(); } catch { }
            }
            _leafPaletteFilters = null;
        }

        private void EnsurePaint()
        {
            _spritePaint ??= new SKPaint
            {
                IsAntialias = false
            };
        }

        private void ReleaseEffectSpritesOnly()
        {
            _spriteKind = ParticleKind.Off;

            if (_spriteImages != null)
            {
                foreach (var img in _spriteImages)
                {
                    try { img?.Dispose(); } catch { }
                }
                _spriteImages = null;
            }

            if (_spriteBitmaps != null)
            {
                foreach (var bmp in _spriteBitmaps)
                {
                    try { bmp?.Dispose(); } catch { }
                }
                _spriteBitmaps = null;
            }
        }

        private void ReleaseCustomImageOnly()
        {
            try { _customImage?.Dispose(); } catch { }
            _customImage = null;

            try { _customBitmap?.Dispose(); } catch { }
            _customBitmap = null;
        }

        private void ReleaseRenderResources()
        {
            if (_spritePaint != null)
            {
                _spritePaint.ColorFilter = null;
                try { _spritePaint.Dispose(); } catch { }
                _spritePaint = null;
            }

            if (_driftPaint != null)
            {
                try { _driftPaint.Dispose(); } catch { }
                _driftPaint = null;
            }

            ReleaseRidgeCache();
            ReleaseDepthOcclusion();

            if (_snowPuffImage != null)
            {
                try { _snowPuffImage.Dispose(); } catch { }
                _snowPuffImage = null;
            }

            DisposeLeafFilters();
            ReleaseEffectSpritesOnly();
            ReleaseCustomImageOnly();
        }
    }
}
