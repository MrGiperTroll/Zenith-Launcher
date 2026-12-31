using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        // Native paths exist only for visible, settled surfaces. Limit both the
        // number of retained objects and geometry size. Large or unusually dense
        // surfaces still render normally with temporary geometry.
        private const int MaxRidgeCacheSurfaces = 64;
        private const int MaxCachedRidgeCells = 1024;
        private readonly Dictionary<DriftSurface, RidgeGeometry> _ridgeCache = new();
        private readonly List<DriftSurface> _unusedRidges = new();

        internal sealed class RidgeRun : IDisposable
        {
            internal readonly SKPath Outer = new();
            internal readonly SKPath Inner = new();
            internal bool HasInner;
            internal float PeakHeight;

            public void Dispose()
            {
                Outer.Dispose();
                Inner.Dispose();
            }
        }

        internal sealed class RidgeGeometry : IDisposable
        {
            internal readonly List<RidgeRun> Runs = new();
            private float[] _heights = [];
            private float _width, _cornerLeft, _cornerRight;
            private bool _synthetic;
            internal bool UsedThisFrame;
            internal int BuildCount { get; private set; }

            internal void Update(DriftSurface surface)
            {
                var heights = surface.Heights!;
                int n = heights.Length;
                float width = surface.Right - surface.Left;
                float left = surface.IsSynthetic ? 0f : MathF.Max(1.0f, surface.CornerRadiusLeft * 0.25f);
                float right = surface.IsSynthetic ? 0f : MathF.Max(1.0f, surface.CornerRadiusRight * 0.25f);
                if (BuildCount > 0 && MathF.Abs(width - _width) < 0.01f &&
                    left == _cornerLeft && right == _cornerRight && surface.IsSynthetic == _synthetic &&
                    _heights.Length == n && heights.AsSpan(0, n).SequenceEqual(_heights))
                    return;

                _width = width;
                _cornerLeft = left;
                _cornerRight = right;
                _synthetic = surface.IsSynthetic;
                if (_heights.Length != n) _heights = new float[n];
                heights.AsSpan(0, n).CopyTo(_heights);
                BuildCount++;

                int used = 0;
                for (int c = 0; c < n;)
                {
                    if (heights[c] < 0.20f) { c++; continue; }
                    int start = c, end = c;
                    float peak = heights[c];
                    while (end + 1 < n && heights[end + 1] >= 0.20f)
                        peak = MathF.Max(peak, heights[++end]);
                    float xStart = MathF.Max(left, start * CellWidthPx - CellWidthPx * 0.5f);
                    float xEnd = MathF.Min(width - right, (end + 1) * CellWidthPx + CellWidthPx * 0.5f);
                    if ((end > start || peak >= 0.45f) && xEnd - xStart >= 4f)
                    {
                        var run = used < Runs.Count ? Runs[used] : new RidgeRun();
                        if (used == Runs.Count) Runs.Add(run);
                        run.Outer.Reset();
                        run.Inner.Reset();
                        run.PeakHeight = peak;
                        run.HasInner = peak > 1.55f;
                        bool taperLeft = !surface.IsSynthetic && start == 0;
                        bool taperRight = !surface.IsSynthetic && end == n - 1;
                        BuildSmoothRidgePath(run.Outer, heights, start, end, taperLeft, taperRight,
                            0f, CellWidthPx, xStart, xEnd, 1.5f, heightOffset: 0f);
                        if (run.HasInner)
                            BuildSmoothRidgePath(run.Inner, heights, start, end, taperLeft, taperRight,
                                0f, CellWidthPx, xStart, xEnd, 1.0f, heightOffset: 1.15f);
                        used++;
                    }
                    c = end + 1;
                }
                for (int i = Runs.Count - 1; i >= used; --i)
                {
                    Runs[i].Dispose();
                    Runs.RemoveAt(i);
                }
            }

            public void Dispose()
            {
                foreach (var run in Runs) run.Dispose();
                Runs.Clear();
                _heights = [];
            }
        }

        private RidgeGeometry GetRidgeCache(DriftSurface surface, out bool transient)
        {
            transient = false;
            int cells = surface.Heights!.Length;
            if (cells > MaxCachedRidgeCells && _ridgeCache.Remove(surface, out var oversized))
                oversized.Dispose();
            if (!_ridgeCache.TryGetValue(surface, out var cache))
            {
                cache = new RidgeGeometry();
                if (_ridgeCache.Count < MaxRidgeCacheSurfaces && cells <= MaxCachedRidgeCells)
                    _ridgeCache.Add(surface, cache);
                else
                    transient = true;
            }
            cache.UsedThisFrame = true;
            cache.Update(surface);
            return cache;
        }

        private void ReleaseRidgeCache()
        {
            foreach (var cache in _ridgeCache.Values) cache.Dispose();
            _ridgeCache.Clear();
            _unusedRidges.Clear();
        }
    }
}
