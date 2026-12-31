using System;
using System.Collections.Generic;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed class DriftSurface
    {
        public string PageKey = string.Empty;
        public string SurfaceId = string.Empty;
        public int SurfaceIdHash;
        public float[]? Heights;
        public float[]? HeightCaps;
        public int CapSeed;
        public int HeightCapsSeed;
        public bool HeightCapsIsSynthetic;
        public float TargetMaxHeightPx = ParticleVisualHandler.DefaultSnowMaxHeightPx;
        public float HeightCapsMaxHeightPx;
        public float[]? PendingSavedFloats;
        public byte[]? PendingSavedBytes;
        public int PendingSavedVersion = 1;
        public List<SettledLeaf>? Leaves;
        public List<SettledLeaf>? PendingSavedLeaves;
        public bool LeafLayoutDirty;
        public int CellCount;
        public float Width;
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
        public float PrevLeft;
        public float PrevTop;
        public float PrevRight;
        public float PrevBottom;
        public float PrevScrollX;
        public float PrevScrollY;
        public float ClipLeft;
        public float ClipTop;
        public float ClipRight;
        public float ClipBottom;
        public float CornerRadiusLeft;
        public float CornerRadiusRight;
        public bool HasClipRect;
        public bool IsVisibleInFrame;
        public bool HasBeenPositioned;
        public bool VisitedThisFrame;
        public bool NeedsRelaxation;
        public bool IsSynthetic;
        public float MaxHeight;
        public float FadeOpacity = 1.0f;

        public bool HasLeaves => (Leaves is { Count: > 0 }) || (PendingSavedLeaves is { Count: > 0 });
        public bool HasSnow => MaxHeight > 0.25f || (PendingSavedFloats is { Length: > 0 }) || (PendingSavedBytes is { Length: > 0 }) || HasLeaves;
    }

    internal sealed partial class ParticleVisualHandler
    {
        internal IReadOnlyList<DriftSurface> VisibleSurfaces => _visibleSurfaces;

        internal void SyncSurfacesFromBridge(string activePageKey)
        {
            if (!_bridge.TryCopySnapshots(ref _localSnapshots, out int newCount, ref _lastSnapshotVersion))
                return;

            _localSnapshotCount = newCount;
            _depthOcclusionDirty = true;

            // Swap visible tracking lists
            _prevVisibleSurfaces.Clear();
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                s.VisitedThisFrame = false;
                _prevVisibleSurfaces.Add(s);
            }
            _visibleSurfaces.Clear();

            for (int i = 0; i < _localSnapshotCount; i++)
            {
                ref readonly var snap = ref _localSnapshots[i];
                // Accept both live catalog panels until retirement actually hides
                // them. This follows the visual seam, not the selected tab event.
                if (!IsSurfaceVisibleOnPage(snap.PageKey, activePageKey)) continue;
                if (!snap.IsVisible && snap.PageKey.StartsWith("Catalog:", StringComparison.Ordinal)) continue;
                var s = GetOrCreateSurface(snap.PageKey, snap.SurfaceId);
                if (s.VisitedThisFrame && s.IsVisibleInFrame) continue;

                if (!snap.IsVisible)
                {
                    if (_tabTransitionGraceSec <= 0f
                        && s.IsVisibleInFrame
                        && s.HasSnow
                        && !s.IsSynthetic
                        && !s.HasClipRect
                        && snap.IsScopeActive
                        && IsPageKeyActiveForShedding(s.PageKey))
                    {
                        ShedSnowFromSurface(s, 1.0f, 0f, 15f);
                    }
                    s.IsVisibleInFrame = false;
                    s.HasBeenPositioned = false;
                    s.FadeOpacity = 0.0f;
                    s.VisitedThisFrame = true;
                    continue;
                }

                float width = MathF.Max(8f, snap.Right - snap.Left);
                EnsureSurfaceWidth(s, width);

                if (s.PendingSavedFloats != null)
                {
                    UnpackFloatsIntoSurface(s, s.PendingSavedFloats);
                    s.PendingSavedFloats = null;
                    s.PendingSavedBytes = null;
                }
                else if (s.PendingSavedBytes != null)
                {
                    UnpackBytesIntoSurface(s, s.PendingSavedBytes, s.PendingSavedVersion);
                    s.PendingSavedBytes = null;
                }
                if (s.PendingSavedLeaves != null)
                {
                    UnpackLeavesIntoSurface(s, s.PendingSavedLeaves);
                    s.PendingSavedLeaves = null;
                }

                if (s.HasBeenPositioned && _tabTransitionGraceSec <= 0f && !s.IsSynthetic)
                {
                    float dx = snap.Left - s.PrevLeft;
                    float dy = snap.Top - s.PrevTop;
                    float scrollDx = snap.ScrollOffsetX - s.PrevScrollX;
                    float scrollDy = snap.ScrollOffsetY - s.PrevScrollY;

                    bool isScrolling = MathF.Abs(scrollDx) > 1.5f || MathF.Abs(scrollDy) > 1.5f;
                    float layoutDx = dx + scrollDx;
                    float layoutDy = dy + scrollDy;

                    // Violent layout shift inside the active tab sheds part of pile (never during scroll or tab swap)
                    float layoutJump = MathF.Max(MathF.Abs(layoutDx), MathF.Abs(layoutDy));
                    if (!isScrolling && s.HasSnow && !s.PageKey.StartsWith("Catalog:", StringComparison.Ordinal) && (layoutJump > 22.0f || MathF.Abs(dy) > 60.0f))
                    {
                        float shakeFraction = Math.Clamp((MathF.Max(layoutJump, MathF.Abs(dy)) - 18f) / 65f, 0.25f, 0.72f);
                        float shedVx = Math.Clamp(-dx * 0.55f, -110f, 110f);
                        float shedVy = Math.Clamp(-dy * 0.28f, 14f, 90f);
                        ShedSnowFromSurface(s, shakeFraction, shedVx, shedVy);
                    }
                }

                s.Left = snap.Left;
                s.Top = snap.Top;
                s.Right = snap.Right;
                s.Bottom = snap.Bottom;
                s.PrevLeft = snap.Left;
                s.PrevTop = snap.Top;
                s.PrevRight = snap.Right;
                s.PrevBottom = snap.Bottom;
                s.PrevScrollX = snap.ScrollOffsetX;
                s.PrevScrollY = snap.ScrollOffsetY;
                s.ClipLeft = snap.ClipLeft;
                s.ClipTop = snap.ClipTop;
                s.ClipRight = snap.ClipRight;
                s.ClipBottom = snap.ClipBottom;
                s.HasClipRect = snap.HasClipRect;
                s.CornerRadiusLeft = snap.CornerRadiusLeft;
                s.CornerRadiusRight = snap.CornerRadiusRight;
                if (s.PageKey.StartsWith("Catalog:", StringComparison.Ordinal))
                    // Previously settled snow is part of the live, moving card.
                    // Its visibility is driven by the same viewport clip, not a
                    // second fade that restarts on reversals and list recycling.
                    s.FadeOpacity = 1f;
                else if (!s.IsVisibleInFrame && !s.IsSynthetic)
                    s.FadeOpacity = 0.0f;
                s.IsVisibleInFrame = true;
                s.HasBeenPositioned = true;
                s.VisitedThisFrame = true;

                _visibleSurfaces.Add(s);
            }

            // Surfaces that disappeared completely from snapshots (detached / deactivated)
            for (int i = 0; i < _prevVisibleSurfaces.Count; i++)
            {
                var s = _prevVisibleSurfaces[i];
                if (s.VisitedThisFrame || s.IsSynthetic) continue;

                if (_tabTransitionGraceSec <= 0f
                    && !s.HasClipRect
                    && s.IsVisibleInFrame
                    && s.HasSnow
                    && IsPageKeyActiveForShedding(s.PageKey))
                {
                    ShedSnowFromSurface(s, 1.0f, 0f, 15f);
                }

                s.IsVisibleInFrame = false;
                s.HasBeenPositioned = false;
                s.FadeOpacity = 0.0f;
            }
        }

        private void EnsureBottomEdgeSurfaceSync()
        {
            const string bottomPage = "Chrome";
            const string bottomId = "window_bottom_edge";

            if (!_snowBottomAccumulationEnabled || _width < 12f || _height < 24f)
            {
                for (int i = _visibleSurfaces.Count - 1; i >= 0; i--)
                {
                    var s = _visibleSurfaces[i];
                    if (string.Equals(s.PageKey, bottomPage, StringComparison.Ordinal)
                        && string.Equals(s.SurfaceId, bottomId, StringComparison.Ordinal))
                    {
                        s.IsVisibleInFrame = false;
                        _visibleSurfaces.RemoveAt(i);
                    }
                }
                return;
            }

            var bottomSurface = GetOrCreateSurface(bottomPage, bottomId);
            EnsureSurfaceWidth(bottomSurface, _width);

            if (bottomSurface.PendingSavedFloats != null)
            {
                UnpackFloatsIntoSurface(bottomSurface, bottomSurface.PendingSavedFloats);
                bottomSurface.PendingSavedFloats = null;
                bottomSurface.PendingSavedBytes = null;
            }
            else if (bottomSurface.PendingSavedBytes != null)
            {
                UnpackBytesIntoSurface(bottomSurface, bottomSurface.PendingSavedBytes, bottomSurface.PendingSavedVersion);
                bottomSurface.PendingSavedBytes = null;
            }
            if (bottomSurface.PendingSavedLeaves != null)
            {
                UnpackLeavesIntoSurface(bottomSurface, bottomSurface.PendingSavedLeaves);
                bottomSurface.PendingSavedLeaves = null;
            }

            bottomSurface.Left = 0f;
            bottomSurface.Top = _height - 1.5f;
            bottomSurface.Right = _width;
            bottomSurface.Bottom = _height;
            bottomSurface.PrevLeft = bottomSurface.Left;
            bottomSurface.PrevTop = bottomSurface.Top;
            bottomSurface.PrevRight = bottomSurface.Right;
            bottomSurface.PrevBottom = bottomSurface.Bottom;
            bottomSurface.HasClipRect = false;
            bottomSurface.CornerRadiusLeft = 8f;
            bottomSurface.CornerRadiusRight = 8f;
            bottomSurface.IsSynthetic = true;
            bottomSurface.IsVisibleInFrame = true;
            bottomSurface.HasBeenPositioned = true;
            bottomSurface.VisitedThisFrame = true;

            bool present = false;
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                if (ReferenceEquals(_visibleSurfaces[i], bottomSurface))
                {
                    present = true;
                    break;
                }
            }
            if (!present)
                _visibleSurfaces.Add(bottomSurface);
        }

        private bool IsPageKeyActiveForShedding(string pageKey)
        {
            // Catalog cards are recycled on every query, including cache hits.
            if (pageKey.StartsWith("Catalog:", StringComparison.Ordinal)) return false;
            if (string.Equals(pageKey, "Chrome", StringComparison.Ordinal))
                return true;
            if (string.Equals(pageKey, "LaunchBar", StringComparison.Ordinal))
                return string.Equals(_activePageKey, "Profiles", StringComparison.Ordinal)
                    || _activePageKey.StartsWith("Catalog:", StringComparison.Ordinal)
                    || string.Equals(_activePageKey, "Modpacks", StringComparison.Ordinal);
            return string.Equals(pageKey, _activePageKey, StringComparison.Ordinal);
        }

        private DriftSurface GetOrCreateSurface(string pageKey, string surfaceId)
        {
            return GetOrCreateSurface(ActiveDriftStore, pageKey, surfaceId, _sessionSnowCapSeed, _snowMaxHeight);
        }

        private static DriftSurface GetOrCreateSurface(
            Dictionary<string, Dictionary<string, DriftSurface>> store,
            string pageKey,
            string surfaceId,
            int capSeed = 0,
            float targetMaxHeightPx = DefaultSnowMaxHeightPx)
        {
            if (!store.TryGetValue(pageKey, out var pageDict))
            {
                pageDict = new Dictionary<string, DriftSurface>(StringComparer.Ordinal);
                store[pageKey] = pageDict;
            }

            if (!pageDict.TryGetValue(surfaceId, out var s))
            {
                s = new DriftSurface
                {
                    PageKey = pageKey,
                    SurfaceId = surfaceId,
                    SurfaceIdHash = surfaceId.GetHashCode(StringComparison.Ordinal),
                    CapSeed = capSeed,
                    TargetMaxHeightPx = Math.Clamp(targetMaxHeightPx > 0 ? targetMaxHeightPx : DefaultSnowMaxHeightPx, 6.0f, 48.0f)
                };
                pageDict[surfaceId] = s;
            }
            else
            {
                if (s.CapSeed == 0 && capSeed != 0)
                    s.CapSeed = capSeed;
                s.TargetMaxHeightPx = Math.Clamp(targetMaxHeightPx > 0 ? targetMaxHeightPx : DefaultSnowMaxHeightPx, 6.0f, 48.0f);
            }

            return s;
        }

        internal static void EnsureSurfaceWidth(DriftSurface s, float width)
        {
            int newCells = Math.Max(2, (int)MathF.Ceiling(width / CellWidthPx));
            var previousHeights = s.Heights;
            bool metadataMismatch = s.CellCount != newCells;
            bool needsResample = previousHeights != null && previousHeights.Length != newCells;
            if (!needsResample && s.CellCount == newCells && MathF.Abs(s.Width - width) < 2f)
            {
                if (s.HeightCaps == null || s.HeightCaps.Length != newCells
                    || s.HeightCapsSeed != s.CapSeed
                    || s.HeightCapsIsSynthetic != s.IsSynthetic
                    || MathF.Abs(s.HeightCapsMaxHeightPx - s.TargetMaxHeightPx) > 0.05f)
                    EnsureHeightCapsAllocated(s);
                return;
            }

            float oldWidth = s.Width;
            // Derive the source length from its actual buffer, not the metadata:
            // a prior interrupted resize may have left them inconsistent.
            var nextHeights = needsResample ? ResampleHeights(previousHeights!, newCells) : previousHeights;

            // Commit the matching shape metadata and storage before any consumer
            // (peak recomputation, caps, collision, persistence or rendering) reads them.
            // In particular, shrinking previously recomputed with the old cell count.
            s.Width = width;
            s.CellCount = newCells;
            s.Heights = nextHeights;
            if (nextHeights != null && (needsResample || metadataMismatch))
            {
                RecomputeMaxHeight(s);
                s.NeedsRelaxation = s.MaxHeight > 0.25f;
            }

            if (s.Leaves is { Count: > 0 } && oldWidth > 8f)
            {
                s.LeafLayoutDirty = true;
                float ratio = width / oldWidth;
                for (int i = 0; i < s.Leaves.Count; i++)
                {
                    var leaf = s.Leaves[i];
                    leaf.RelX = Math.Clamp(leaf.RelX * ratio, 2f, MathF.Max(2f, width - 2f));
                    s.Leaves[i] = leaf;
                }
            }
            EnsureHeightCapsAllocated(s);
        }

        // Area-weight the old cells over the new normalized width rather than
        // sampling isolated points. This keeps narrow peaks from disappearing
        // and preserves mean accumulation height on both shrink and expansion.
        private static float[] ResampleHeights(float[] source, int newCells)
        {
            var result = new float[newCells];
            if (source.Length == 0) return result;
            double scale = source.Length / (double)newCells;
            for (int i = 0; i < newCells; i++)
            {
                double start = i * scale, end = (i + 1) * scale;
                int first = Math.Clamp((int)Math.Floor(start), 0, source.Length - 1);
                int last = Math.Clamp((int)Math.Ceiling(end) - 1, first, source.Length - 1);
                double sum = 0;
                for (int cell = first; cell <= last; cell++)
                {
                    double weight = Math.Max(0d, Math.Min(end, cell + 1d) - Math.Max(start, cell));
                    sum += source[cell] * weight;
                }
                result[i] = (float)(sum / scale);
            }
            return result;
        }

        internal static void EnsureHeightsAllocated(DriftSurface s)
        {
            int count = Math.Max(2, s.CellCount);
            if (s.Heights == null)
                s.Heights = new float[count];
            else if (s.Heights.Length != count)
            {
                s.Heights = ResampleHeights(s.Heights, count);
                RecomputeMaxHeight(s);
            }
            s.CellCount = count;
        }

        private static float NextCapUnitFloat(ref uint state)
        {
            state = state * 1664525u + 1013904223u;
            return (state >> 8) * (1.0f / 16777216.0f);
        }

        internal static float[] EnsureHeightCapsAllocated(DriftSurface s)
        {
            int n = Math.Max(2, s.CellCount);
            if (s.CapSeed == 0)
                s.CapSeed = Random.Shared.Next(1, int.MaxValue);

            float targetCap = Math.Clamp(s.TargetMaxHeightPx > 0 ? s.TargetMaxHeightPx : DefaultSnowMaxHeightPx, 6.0f, 48.0f);

            if (s.HeightCaps != null
                && s.HeightCaps.Length == n
                && s.HeightCapsSeed == s.CapSeed
                && s.HeightCapsIsSynthetic == s.IsSynthetic
                && MathF.Abs(s.HeightCapsMaxHeightPx - targetCap) <= 0.05f)
            {
                return s.HeightCaps;
            }

            var caps = new float[n];
            uint state = (uint)(s.CapSeed ^ (s.SurfaceIdHash * unchecked((int)2654435761)));
            if (state == 0)
                state = 0x9E3779B9u;

            _ = NextCapUnitFloat(ref state);
            _ = NextCapUnitFloat(ref state);

            float widthPx = MathF.Max(24.0f, s.Width > 0 ? s.Width : n * CellWidthPx);
            float twoPi = MathF.PI * 2.0f;

            // Combine randomized low- and mid-frequency waves to form natural hills and dips (~45%..100% of SnowMaxHeight)
            float f1 = twoPi / MathF.Max(190.0f, widthPx * (0.62f + NextCapUnitFloat(ref state) * 0.24f));
            float f2 = twoPi / MathF.Max(105.0f, widthPx * (0.31f + NextCapUnitFloat(ref state) * 0.14f));
            float f3 = twoPi / MathF.Max(64.0f, widthPx * (0.16f + NextCapUnitFloat(ref state) * 0.09f));
            float f4 = twoPi / MathF.Max(42.0f, 38.0f + NextCapUnitFloat(ref state) * 32.0f);

            float w1 = 0.44f + NextCapUnitFloat(ref state) * 0.14f;
            float w2 = 0.24f + NextCapUnitFloat(ref state) * 0.12f;
            float w3 = 0.14f + NextCapUnitFloat(ref state) * 0.10f;
            float w4 = 0.06f + NextCapUnitFloat(ref state) * 0.07f;

            float ph1 = NextCapUnitFloat(ref state) * twoPi;
            float ph2 = NextCapUnitFloat(ref state) * twoPi;
            float ph3 = NextCapUnitFloat(ref state) * twoPi;
            float ph4 = NextCapUnitFloat(ref state) * twoPi;

            float minRaw = float.MaxValue;
            float maxRaw = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float x = i * CellWidthPx;
                float raw = w1 * MathF.Sin(x * f1 + ph1)
                    + w2 * MathF.Sin(x * f2 + ph2)
                    + w3 * MathF.Sin(x * f3 + ph3)
                    + w4 * MathF.Sin(x * f4 + ph4);
                if (raw < minRaw) minRaw = raw;
                if (raw > maxRaw) maxRaw = raw;
            }

            float peakCap = s.IsSynthetic ? MathF.Min(58.0f, targetCap * 1.25f) : targetCap;
            float valleyRatio = 0.44f + NextCapUnitFloat(ref state) * 0.08f; // ~44%-52% trough depth
            float peakRatio = 0.94f + NextCapUnitFloat(ref state) * 0.06f;   // ~94%-100% hill crest
            float rawSpan = MathF.Max(0.42f, maxRaw - minRaw);

            for (int i = 0; i < n; i++)
            {
                float x = i * CellWidthPx;
                float raw = w1 * MathF.Sin(x * f1 + ph1)
                    + w2 * MathF.Sin(x * f2 + ph2)
                    + w3 * MathF.Sin(x * f3 + ph3)
                    + w4 * MathF.Sin(x * f4 + ph4);
                float u = Math.Clamp((raw - minRaw) / rawSpan, 0.0f, 1.0f);
                caps[i] = MathF.Max(2.5f, peakCap * (valleyRatio + u * (peakRatio - valleyRatio)));
            }

            s.HeightCaps = caps;
            s.HeightCapsSeed = s.CapSeed;
            s.HeightCapsIsSynthetic = s.IsSynthetic;
            s.HeightCapsMaxHeightPx = targetCap;
            return caps;
        }

        internal static void RecomputeMaxHeight(DriftSurface s)
        {
            var h = s.Heights;
            if (h == null)
            {
                s.MaxHeight = 0f;
                return;
            }
            float max = 0f;
            for (int i = 0; i < h.Length; i++)
            {
                if (h[i] > max) max = h[i];
            }
            s.MaxHeight = max;
        }
    }
}
