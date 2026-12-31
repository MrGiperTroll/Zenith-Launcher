using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private enum DepthPass { All, Rear, Front }

        // Depth is fixed from a salted per-descent seed, independent of landing
        // edge selection. A new descent receives a new seed on respawn.
        internal static bool IsRearDepth(uint seed)
        {
            uint v = seed ^ 0xc2b2ae35u;
            v ^= v >> 16; v = unchecked(v * 0x7feb352du);
            v ^= v >> 15; v = unchecked(v * 0x846ca68bu);
            v ^= v >> 16;
            return v < 0x73333333u; // approximately 45% rear, 55% front
        }

        private bool DepthLayersActive =>
            _snowEvenSettlingEnabled && _snowPhysicsEnabled && IsWeatherPhysicsKind(_kind);

        // The workspace overlay is physically above the UI. Render rear sprites
        // only outside the actual visible card silhouettes, while the front
        // pass stays visible on cards. A clipped sprite crosses edges pixel by
        // pixel instead of fading its entire image when its center crosses.
        private DepthOcclusionGeometry? _depthOcclusion;
        private bool _depthOcclusionDirty = true;

        internal DepthOcclusionGeometry GetDepthOcclusion()
        {
            _depthOcclusion ??= new();
            if (_depthOcclusionDirty)
            {
                _depthOcclusion.Rebuild(_visibleSurfaces, _activePageKey);
                _depthOcclusionDirty = false;
            }
            return _depthOcclusion;
        }

        private void ReleaseDepthOcclusion()
        {
            _depthOcclusion?.Dispose();
            _depthOcclusion = null;
            _depthOcclusionDirty = true;
        }

        private void RenderRearSprites(SKCanvas canvas, SKImage[] sprites)
        {
            var mask = GetDepthOcclusion().Path;
            if (mask.IsEmpty)
            {
                RenderMinecraftSprites(canvas, sprites, DepthPass.Rear);
                return;
            }

            canvas.Save();
            try
            {
                canvas.ClipPath(mask, SKClipOperation.Difference, antialias: true);
                RenderMinecraftSprites(canvas, sprites, DepthPass.Rear);
            }
            finally { canvas.Restore(); }
        }

        internal sealed class DepthOcclusionGeometry : IDisposable
        {
            internal SKPath Path { get; } = new();
            internal int BuildCount { get; private set; }

            internal void Rebuild(IReadOnlyList<DriftSurface> visible, string activePage)
            {
                Path.Rewind();
                // Clockwise closed contours with winding fill form a union;
                // overlapping cards cannot punch transparent holes in the mask.
                Path.FillType = SKPathFillType.Winding;
                BuildCount++;

                for (int i = 0; i < visible.Count; i++)
                {
                    var s = visible[i];
                    if (s.IsSynthetic || !s.IsVisibleInFrame || !IsSurfaceVisibleOnPage(s.PageKey, activePage))
                        continue;

                    float l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
                    if (s.HasClipRect)
                    {
                        l = MathF.Max(l, s.ClipLeft);
                        t = MathF.Max(t, s.ClipTop);
                        r = MathF.Min(r, s.ClipRight);
                        b = MathF.Min(b, s.ClipBottom);
                    }
                    if (!float.IsFinite(l) || !float.IsFinite(t) ||
                        !float.IsFinite(r) || !float.IsFinite(b) || r <= l || b <= t)
                        continue;

                    // The collider carries the two top corner radii. A viewport
                    // cut is a straight edge (not an additional rounded card).
                    float maxRadius = MathF.Min(r - l, b - t) * .5f;
                    float leftRadius = float.IsFinite(s.CornerRadiusLeft)
                        ? Math.Clamp(s.CornerRadiusLeft, 0, maxRadius) : 0;
                    float rightRadius = float.IsFinite(s.CornerRadiusRight)
                        ? Math.Clamp(s.CornerRadiusRight, 0, maxRadius) : 0;
                    float tl = l > s.Left || t > s.Top ? 0 : leftRadius;
                    float tr = r < s.Right || t > s.Top ? 0 : rightRadius;
                    float bl = l > s.Left || b < s.Bottom ? 0 : leftRadius;
                    float br = r < s.Right || b < s.Bottom ? 0 : rightRadius;

                    if (tl == 0 && tr == 0 && bl == 0 && br == 0)
                    {
                        Path.AddRect(new SKRect(l, t, r, b), SKPathDirection.Clockwise);
                        continue;
                    }

                    Path.MoveTo(l + tl, t);
                    Path.LineTo(r - tr, t);
                    if (tr > 0) Path.QuadTo(r, t, r, t + tr);
                    Path.LineTo(r, b - br);
                    if (br > 0) Path.QuadTo(r, b, r - br, b);
                    Path.LineTo(l + bl, b);
                    if (bl > 0) Path.QuadTo(l, b, l, b - bl);
                    Path.LineTo(l, t + tl);
                    if (tl > 0) Path.QuadTo(l, t, l + tl, t);
                    Path.Close();
                }
            }

            public void Dispose() => Path.Dispose();
        }
    }
}
