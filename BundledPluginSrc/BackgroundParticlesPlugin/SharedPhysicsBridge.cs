using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SkiaSharp;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    /// <summary>
    /// Lock-protected double-buffered bridge between UI thread and render thread.
    /// Eliminates per-frame and per-pointer-move heap allocations.
    /// </summary>
    internal sealed class SharedPhysicsBridge
    {
        private readonly object _snapshotLock = new();
        private PluginColliderSnapshot[] _buffer = [];
        private int _count;
        private int _version;

        private readonly object _pointerLock = new();
        private float _cursorX;
        private float _cursorY;
        private bool _cursorActive;
        private bool _rightButtonDown;
        private bool _cursorResetPending;
        private long _lastPointerPublishTicks;
        private int _cursorVersion;

        private readonly object _persistLock = new();
        private WeatherAccumulationData? _latestPersistence;
        private long _latestPersistenceGeneration;

        public void PublishSnapshots(List<PluginColliderSnapshot> list)
        {
            lock (_snapshotLock)
            {
                int needed = list.Count;
                if (_buffer.Length < needed)
                {
                    _buffer = new PluginColliderSnapshot[Math.Max(needed, _buffer.Length * 2)];
                }
                for (int i = 0; i < needed; i++)
                {
                    _buffer[i] = list[i];
                }
                _count = needed;
                _version++;
            }
        }

        public bool TryCopySnapshots(ref PluginColliderSnapshot[] target, out int count, ref int lastVersion)
        {
            lock (_snapshotLock)
            {
                if (_version == lastVersion)
                {
                    count = 0;
                    return false;
                }

                lastVersion = _version;
                count = _count;
                if (target.Length < count)
                {
                    target = new PluginColliderSnapshot[Math.Max(count, target.Length * 2)];
                }
                if (count > 0)
                {
                    Array.Copy(_buffer, 0, target, 0, count);
                }
                return true;
            }
        }

        public void PublishPointer(float x, float y, bool active, bool rightButtonDown)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_pointerLock)
            {
                if (!active || (_lastPointerPublishTicks != 0 && Stopwatch.GetElapsedTime(_lastPointerPublishTicks, now).TotalMilliseconds > 110.0))
                {
                    _cursorResetPending = true;
                }
                _cursorX = x;
                _cursorY = y;
                _cursorActive = active;
                _rightButtonDown = active && rightButtonDown;
                _lastPointerPublishTicks = active ? now : 0;
                _cursorVersion++;
            }
        }

        public void ReleaseRightButton()
        {
            lock (_pointerLock)
            {
                if (_rightButtonDown)
                {
                    _rightButtonDown = false;
                    _cursorVersion++;
                }
            }
        }

        public void ResetCursorMotion(bool deactivate)
        {
            lock (_pointerLock)
            {
                _cursorResetPending = true;
                _lastPointerPublishTicks = 0;
                if (deactivate)
                {
                    _cursorActive = false;
                    _rightButtonDown = false;
                }
                _cursorVersion++;
            }
        }

        public void ClearPointer()
        {
            ResetCursorMotion(deactivate: true);
        }

        public bool TryReadPointer(ref int lastVersion, out float x, out float y, out bool active, out bool rightButtonDown, out bool resetVelocity)
        {
            lock (_pointerLock)
            {
                if (_cursorVersion == lastVersion)
                {
                    x = _cursorX;
                    y = _cursorY;
                    active = _cursorActive;
                    rightButtonDown = _rightButtonDown;
                    resetVelocity = false;
                    return false;
                }

                lastVersion = _cursorVersion;
                x = _cursorX;
                y = _cursorY;
                active = _cursorActive;
                rightButtonDown = _rightButtonDown;
                resetVelocity = _cursorResetPending;
                _cursorResetPending = false;
                return true;
            }
        }

        public void SetLatestPersistence(WeatherAccumulationData data, long generation)
        {
            lock (_persistLock)
            {
                if (generation < _latestPersistenceGeneration)
                    return;
                _latestPersistence = data;
                _latestPersistenceGeneration = generation;
            }
        }

        public bool HasLatestPersistence()
        {
            lock (_persistLock)
            {
                return _latestPersistence != null;
            }
        }

        public (WeatherAccumulationData? Data, long Generation) TakeLatestPersistenceCopyWithGeneration()
        {
            lock (_persistLock)
            {
                return (_latestPersistence, _latestPersistenceGeneration);
            }
        }

        public WeatherAccumulationData? TakeLatestPersistenceCopy()
        {
            lock (_persistLock)
            {
                return _latestPersistence;
            }
        }

        public void ResetLatestPersistence()
        {
            lock (_persistLock)
            {
                _latestPersistence = null;
                _latestPersistenceGeneration = WeatherAccumulationStore.CurrentGeneration;
            }
        }
    }

    private sealed class ConfigMsg
    {
        public readonly ParticleKind Kind;
        public readonly string LeafPalette;
        public readonly int Count;
        public readonly float Speed;
        public readonly float Wind;
        public readonly float Size;
        public readonly float Opacity;
        public readonly float Width;
        public readonly float Height;
        public readonly bool Paused;
        public readonly bool SnowPhysicsEnabled;
        public readonly bool SnowBottomAccumulationEnabled;
        public readonly bool SnowEvenSettlingEnabled;
        public readonly bool SnowCursorInteractionEnabled;
        public readonly bool SnowCursorWakeEnabled;
        public readonly bool SnowHoverPopEnabled;
        public readonly bool SnowPersistenceEnabled;
        public readonly float SnowAccumulationRate;
        public readonly float SnowMaxHeight;
        public readonly string ActivePageKey;
        public readonly bool IsModalOccluded;
        public readonly bool HasBitmapUpdate;
        public readonly SKBitmap? CustomBitmap;

        public ConfigMsg(
            ParticleKind kind,
            string leafPalette,
            int count,
            float speed,
            float wind,
            float size,
            float opacity,
            float width,
            float height,
            bool paused,
            bool snowPhysicsEnabled,
            bool snowBottomAccumulationEnabled,
            bool snowEvenSettlingEnabled,
            bool snowCursorInteractionEnabled,
            bool snowCursorWakeEnabled,
            bool snowHoverPopEnabled,
            bool snowPersistenceEnabled,
            float snowAccumulationRate,
            float snowMaxHeight,
            string activePageKey,
            bool isModalOccluded,
            bool hasBitmapUpdate,
            SKBitmap? customBitmap)
        {
            Kind = kind;
            LeafPalette = leafPalette;
            Count = count;
            Speed = speed;
            Wind = wind;
            Size = size;
            Opacity = opacity;
            Width = width;
            Height = height;
            Paused = paused;
            SnowPhysicsEnabled = snowPhysicsEnabled;
            SnowBottomAccumulationEnabled = snowBottomAccumulationEnabled;
            SnowEvenSettlingEnabled = snowEvenSettlingEnabled;
            SnowCursorInteractionEnabled = snowCursorInteractionEnabled;
            SnowCursorWakeEnabled = snowCursorWakeEnabled;
            SnowHoverPopEnabled = snowHoverPopEnabled;
            SnowPersistenceEnabled = snowPersistenceEnabled;
            SnowAccumulationRate = snowAccumulationRate;
            SnowMaxHeight = snowMaxHeight;
            ActivePageKey = activePageKey;
            IsModalOccluded = isModalOccluded;
            HasBitmapUpdate = hasBitmapUpdate;
            CustomBitmap = customBitmap;
        }
    }

    private sealed class SpriteBatchMsg
    {
        public readonly ParticleKind Kind;
        public readonly SKBitmap[] Bitmaps;

        public SpriteBatchMsg(ParticleKind kind, SKBitmap[] bitmaps)
        {
            Kind = kind;
            Bitmaps = bitmaps;
        }
    }

    private sealed class ViewportSizeMsg
    {
        public readonly float Width;
        public readonly float Height;

        public ViewportSizeMsg(float width, float height)
        {
            Width = width;
            Height = height;
        }
    }

    private sealed class PauseMsg
    {
        public readonly bool Paused;
        public PauseMsg(bool paused) => Paused = paused;
    }

    private sealed class LoadSnowMsg
    {
        public readonly WeatherAccumulationData Data;
        public readonly long Generation;
        public LoadSnowMsg(WeatherAccumulationData data, long generation)
        {
            Data = data;
            Generation = generation;
        }
    }

    private sealed class ClearSnowMsg
    {
        public static readonly ClearSnowMsg Instance = new();
        private ClearSnowMsg() { }
    }

    private sealed class FlushSnowMsg
    {
        public readonly ManualResetEventSlim? Signal;
        public FlushSnowMsg(ManualResetEventSlim? signal = null) => Signal = signal;
    }

    private sealed class ShutdownMsg
    {
        public static readonly ShutdownMsg Instance = new();
        private ShutdownMsg() { }
    }
}
