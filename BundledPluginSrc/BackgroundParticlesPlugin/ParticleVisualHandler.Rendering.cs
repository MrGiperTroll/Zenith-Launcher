using System;
using SkiaSharp;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private bool IsSurfaceVisibleOnCurrentPage(string pageKey) =>
            IsSurfaceVisibleOnPage(pageKey, _activePageKey);

        internal static bool IsSurfaceVisibleOnPage(string pageKey, string activePageKey)
        {
            // During a live catalog swipe both actual panels are visible, not
            // just the destination selected in the view model. Snapshots carry
            // effective visibility and clipping, so keep snow on those panels.
            if (pageKey.StartsWith("Catalog:", StringComparison.Ordinal))
                return activePageKey.StartsWith("Catalog:", StringComparison.Ordinal) || activePageKey == "Modpacks";
            if (pageKey == "Chrome") return true;
            if (pageKey == "LaunchBar")
                return activePageKey == "Profiles" || activePageKey.StartsWith("Catalog:", StringComparison.Ordinal) || activePageKey == "Modpacks";
            if (pageKey == "Settings:Sidebar")
                return activePageKey.StartsWith("Settings:", StringComparison.Ordinal);
            return string.Equals(pageKey, activePageKey, StringComparison.Ordinal);
        }

        private void RenderSnowDrifts(SKCanvas canvas)
        {
            if (_visibleSurfaces.Count == 0)
            {
                ReleaseRidgeCache();
                return;
            }

            _driftPaint ??= new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            var paint = _driftPaint;
            float baseOpacityFactor = 0.80f + _opacity * 0.20f;

            foreach (var cache in _ridgeCache.Values)
                cache.UsedThisFrame = false;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (s.Heights == null || s.MaxHeight < 0.25f || s.CellCount <= 0) continue;
                if (!s.IsSynthetic && !IsSurfaceVisibleOnCurrentPage(s.PageKey)) continue;
                float surfaceOpacity = baseOpacityFactor * (s.IsSynthetic ? 1.0f : s.FadeOpacity);
                if (surfaceOpacity < 0.02f) continue;
                if (s.HasClipRect && (s.Top < s.ClipTop - 1.5f || s.Top > s.ClipBottom + 1.5f ||
                    s.Right <= s.ClipLeft || s.Left >= s.ClipRight)) continue;

                // Geometry uses local card coordinates. A live swipe changes only
                // the draw transform/clip; unchanged snow never rebuilds paths.
                var cache = GetRidgeCache(s, out bool transient);
                bool clipped = TryBeginSurfaceClip(canvas, s, s.MaxHeight + 2.0f);
                canvas.Save();
                canvas.Translate(s.Left, s.Top);
                foreach (var run in cache.Runs)
                    DrawCachedSnowPill(canvas, paint, run, surfaceOpacity);
                canvas.Restore();
                if (clipped) canvas.Restore();
                if (transient) cache.Dispose();
            }

            _unusedRidges.Clear();
            foreach (var entry in _ridgeCache)
                if (!entry.Value.UsedThisFrame) _unusedRidges.Add(entry.Key);
            foreach (var key in _unusedRidges)
            {
                _ridgeCache[key].Dispose();
                _ridgeCache.Remove(key);
            }
            _unusedRidges.Clear();
        }

        private void RenderCursorSnowCap(SKCanvas canvas)
        {
            if (!_snowCursorInteractionEnabled || !_cursorActive || _cursorPixelMax < 0.14f)
                return;

            EnsureSnowPuffTexture();
            if (_snowPuffImage == null) return;

            _driftPaint ??= new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            var paint = _driftPaint;
            var img = _snowPuffImage;
            float baseOpacityFactor = 0.88f + _opacity * 0.12f;

            for (int i = 0; i < CursorPixelSlots; i++)
            {
                float h = _cursorPixelSnow[i];
                if (h < 0.12f) continue;

                float t = Math.Clamp(h / CursorPixelMaxSnow, 0.15f, 1.0f);
                float r = 1.05f + t * 1.20f;
                float px = _cursorX + CursorSlotOx[i];
                float py = _cursorY + CursorSlotOy[i] - h * 0.25f;
                byte a = (byte)Math.Clamp((int)MathF.Round(baseOpacityFactor * (0.68f + 0.32f * t) * 255f), 120, 255);

                paint.Color = new SKColor(255, 255, 255, a);
                canvas.DrawImage(img, new SKRect(px - r, py - r, px + r, py + r), LinearSampling, paint);
            }
        }

        private void EnsureSnowPuffTexture()
        {
            if (_snowPuffImage != null) return;

            using var bmp = new SKBitmap(new SKImageInfo(48, 48, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var c = new SKCanvas(bmp);
            c.Clear(SKColors.Transparent);

            using var shader = SKShader.CreateRadialGradient(
                new SKPoint(24f, 24f),
                22f,
                [
                    new SKColor(253, 254, 255, 255),
                    new SKColor(250, 253, 255, 244),
                    new SKColor(238, 247, 255, 132),
                    new SKColor(224, 240, 255, 0)
                ],
                [0.0f, 0.46f, 0.74f, 1.0f],
                SKShaderTileMode.Clamp);

            using var puffPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = shader
            };
            c.DrawCircle(24f, 24f, 22f, puffPaint);
            _snowPuffImage = SKImage.FromBitmap(bmp);
        }

        private void RenderSnowPixelPops(SKCanvas canvas)
        {
            var paint = _spritePaint!;
            paint.ColorFilter = null;
            paint.Style = SKPaintStyle.Fill;
            paint.IsAntialias = false;

            float opacityBase = Math.Clamp(_opacity + 0.25f, 0.55f, 1.0f);

            int remaining = _activePopShards;
            for (int i = 0; i < MaxPixelPopShards && remaining > 0; i++)
            {
                ref readonly var s = ref _popShards[i];
                if (!s.IsActive || s.MaxLife <= 0f) continue;
                remaining--;

                float lifeT = Math.Clamp(s.Life / s.MaxLife, 0f, 1f);
                // Stepped Minecraft-style alpha fade & pixel shrink on the final frames
                float steppedAlpha = lifeT > 0.72f ? 1.0f : (lifeT > 0.45f ? 0.78f : (lifeT > 0.22f ? 0.50f : 0.25f));
                byte a = (byte)Math.Clamp((int)MathF.Round(opacityBase * steppedAlpha * 255f), 0, 255);
                if (a < 2) continue;

                float sz = MathF.Max(1.0f, MathF.Round(lifeT > 0.32f ? s.SizePx : MathF.Max(1.0f, s.SizePx - 1.0f)));
                float half = sz * 0.5f;
                float px = MathF.Round(s.X - half);
                float py = MathF.Round(s.Y - half);

                paint.Color = s.Shade switch
                {
                    1 => new SKColor(220, 238, 255, a),
                    2 => new SKColor(186, 219, 255, a),
                    _ => new SKColor(255, 255, 255, a)
                };

                canvas.DrawRect(px, py, sz, sz, paint);
            }
        }

        private void RenderSnowChunks(SKCanvas canvas)
        {
            EnsureSnowPuffTexture();
            if (_snowPuffImage == null) return;

            _driftPaint ??= new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            var paint = _driftPaint;
            var img = _snowPuffImage;
            float baseOpacityFactor = 0.88f + _opacity * 0.12f;
            float sizeScaleGlobal = 0.86f + 0.22f * Math.Clamp(_size, 0.5f, 1.8f);

            for (int i = MaxParticles; i < TotalParticleSlots; i++)
            {
                ref readonly var p = ref _items[i];
                if (!p.IsActive)
                    continue;

                int minAlpha = p.FadeRate > 0f ? 0 : 115;
                byte alpha = (byte)Math.Clamp((int)MathF.Round(baseOpacityFactor * p.AlphaScale * 255f), minAlpha, 255);
                if (alpha < 2)
                    continue;

                if (p.IsChunk)
                {
                    float r = Math.Clamp(p.SizeScale * 3.1f * sizeScaleGlobal, 1.8f, 4.9f);
                    float rx = r * (1.0f + 0.16f * MathF.Abs(MathF.Sin(p.Phase * 1.7f)));
                    float subR1 = r * 0.68f;
                    float subR2 = r * 0.56f;

                    canvas.Save();
                    canvas.Translate(p.X, p.Y);
                    canvas.RotateRadians(p.Angle);

                    // Granular multi-lobe snow clump instead of liquid drop trail
                    paint.Color = new SKColor(238, 247, 255, (byte)(alpha * 0.85f));
                    canvas.DrawImage(img, new SKRect(-rx * 0.65f - subR1, -r * 0.28f - subR1, -rx * 0.65f + subR1, -r * 0.28f + subR1), LinearSampling, paint);
                    canvas.DrawImage(img, new SKRect(rx * 0.55f - subR2, r * 0.25f - subR2, rx * 0.55f + subR2, r * 0.25f + subR2), LinearSampling, paint);

                    paint.Color = new SKColor(255, 255, 255, alpha);
                    canvas.DrawImage(img, new SKRect(-rx, -r, rx, r), LinearSampling, paint);
                    canvas.Restore();
                }
                else
                {
                    // Tiny crisp white snow dust specks alongside clumps
                    float r = Math.Clamp(p.SizeScale * 2.4f, 1.0f, p.FadeRate > 0f ? 4.4f : 1.85f);
                    byte dustAlpha = (byte)(alpha * 0.85f);
                    paint.Color = new SKColor(255, 255, 255, dustAlpha);
                    canvas.DrawImage(img, new SKRect(p.X - r, p.Y - r, p.X + r, p.Y + r), LinearSampling, paint);
                }
            }
        }

        private bool TryBeginSurfaceClip(SKCanvas canvas, DriftSurface s, float maxAccumHeight)
        {
            bool clipped = false;
            if (s.HasClipRect)
            {
                canvas.Save();
                canvas.ClipRect(new SKRect(s.ClipLeft, s.ClipTop, s.ClipRight, s.ClipBottom));
                clipped = true;
            }

            float snowMinY = s.Top - maxAccumHeight;
            float snowMaxY = s.Top + 2.0f;

            for (int j = 0; j < _visibleSurfaces.Count; j++)
            {
                var other = _visibleSurfaces[j];
                if (ReferenceEquals(other, s) || other.IsSynthetic)
                    continue;
                if (!IsSurfaceVisibleOnCurrentPage(other.PageKey))
                    continue;

                float oL = other.Left;
                float oT = other.Top;
                float oR = other.Right;
                float oB = other.Bottom;

                if (other.HasClipRect)
                {
                    oL = MathF.Max(oL, other.ClipLeft);
                    oT = MathF.Max(oT, other.ClipTop);
                    oR = MathF.Min(oR, other.ClipRight);
                    oB = MathF.Min(oB, other.ClipBottom);
                    if (oR <= oL || oB <= oT)
                        continue;
                }

                if (oR <= s.Left || oL >= s.Right || oB <= snowMinY || oT >= snowMaxY)
                    continue;

                if (!clipped)
                {
                    canvas.Save();
                    clipped = true;
                }

                canvas.ClipRect(new SKRect(oL, oT, oR, oB), SKClipOperation.Difference);
            }

            return clipped;
        }

        private static void DrawCachedSnowPill(SKCanvas canvas, SKPaint paint, RidgeRun run, float surfaceOpacity)
        {
            var outer = run.Outer;
            var inner = run.Inner;
            bool hasInner = run.HasInner;
            float thinFade = Math.Clamp(run.PeakHeight / 1.45f, 0.42f, 1.0f);
            float effectiveAlpha = thinFade * surfaceOpacity;
            byte alpha = (byte)Math.Clamp((int)MathF.Round(effectiveAlpha * 255f), 0, 255);
            byte shadowAlpha = (byte)Math.Clamp((int)MathF.Round(54f * effectiveAlpha), 0, 72);
            if (alpha < 2) return;
            canvas.Save();
            canvas.Translate(0f, 1.3f);
            paint.Color = new SKColor(0, 0, 0, shadowAlpha);
            canvas.DrawPath(outer, paint);
            canvas.Restore();
            paint.Color = new SKColor(208, 228, 248, alpha);
            canvas.DrawPath(outer, paint);
            paint.Color = hasInner
                ? new SKColor(250, 253, 255, alpha)
                : new SKColor(246, 250, 255, alpha);
            canvas.DrawPath(hasInner ? inner : outer, paint);
        }

        private static float ApplyEdgeTaper(float rawH, int cellIndex, int runStart, int runEnd, bool taperLeft, bool taperRight)
        {
            float factor = 1.0f;
            if (taperLeft)
            {
                int d = cellIndex - runStart;
                if (d == 0) factor = MathF.Min(factor, 0.14f);
                else if (d == 1) factor = MathF.Min(factor, 0.48f);
                else if (d == 2) factor = MathF.Min(factor, 0.80f);
            }
            if (taperRight)
            {
                int d = runEnd - cellIndex;
                if (d == 0) factor = MathF.Min(factor, 0.14f);
                else if (d == 1) factor = MathF.Min(factor, 0.48f);
                else if (d == 2) factor = MathF.Min(factor, 0.80f);
            }
            return rawH * factor;
        }

        private static void BuildSmoothRidgePath(
            SKPath path,
            float[] heights,
            int runStart,
            int runEnd,
            bool taperLeft,
            bool taperRight,
            float originLeft,
            float cellW,
            float xStart,
            float xEnd,
            float baseY,
            float heightOffset)
        {
            path.MoveTo(xStart, baseY);

            float firstH = MathF.Max(0f, ApplyEdgeTaper(heights[runStart], runStart, runStart, runEnd, taperLeft, taperRight) - heightOffset);
            float prevX = Math.Clamp(originLeft + (runStart + 0.5f) * cellW, xStart, xEnd);
            float prevY = baseY - firstH;

            // Smooth tapered start into the first peak
            float enterMidX = (xStart + prevX) * 0.5f;
            float enterMidY = baseY - firstH * 0.45f;
            path.QuadTo(xStart, baseY - firstH * 0.12f, enterMidX, enterMidY);

            for (int c = runStart + 1; c <= runEnd; c++)
            {
                float h = MathF.Max(0f, ApplyEdgeTaper(heights[c], c, runStart, runEnd, taperLeft, taperRight) - heightOffset);
                float cx = Math.Clamp(originLeft + (c + 0.5f) * cellW, xStart, xEnd);
                float cy = baseY - h;
                float midX = (prevX + cx) * 0.5f;
                float midY = (prevY + cy) * 0.5f;
                path.QuadTo(prevX, prevY, midX, midY);
                prevX = cx;
                prevY = cy;
            }

            // Smooth tapered tail down to xEnd
            float exitMidX = (prevX + xEnd) * 0.5f;
            float exitMidY = (prevY + baseY) * 0.5f;
            path.QuadTo(prevX, prevY, exitMidX, exitMidY);
            path.QuadTo(xEnd, baseY - (baseY - prevY) * 0.15f, xEnd, baseY);
            path.Close();
        }

        private void RenderLeafOrSakuraPiles(SKCanvas canvas, SKImage[] sprites)
        {
            if (_visibleSurfaces.Count == 0 || sprites.Length == 0)
                return;

            var paint = _spritePaint!;
            int spriteCount = sprites.Length;
            bool useLeafFilters = _kind == ParticleKind.Leaves && _leafPaletteFilters is { Length: > 0 };
            var filters = _leafPaletteFilters;
            int filterCount = filters?.Length ?? 0;

            float baseScale = _kind == ParticleKind.Sakura ? 11.0f * _size : 15.5f * _size;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                var leaves = s.Leaves;
                if (leaves == null || leaves.Count == 0)
                    continue;

                if (!s.IsSynthetic && !IsSurfaceVisibleOnCurrentPage(s.PageKey))
                    continue;

                float surfaceFade = s.IsSynthetic ? 1.0f : s.FadeOpacity;
                if (surfaceFade < 0.02f)
                    continue;

                if (s.HasClipRect)
                {
                    if (s.Top < s.ClipTop - 1.5f || s.Top > s.ClipBottom + 1.5f)
                        continue;
                    if (s.Right <= s.ClipLeft || s.Left >= s.ClipRight)
                        continue;
                }

                float maxLeafH = 0f;
                for (int k = 0; k < leaves.Count; k++)
                {
                    if (leaves[k].OffsetY > maxLeafH) maxLeafH = leaves[k].OffsetY;
                }
                bool clipped = TryBeginSurfaceClip(canvas, s, maxLeafH + baseScale);

                float windAbs = MathF.Abs(_wind);
                float windMag = 0.025f + windAbs * 0.09f;

                for (int j = 0; j < leaves.Count; j++)
                {
                    var leaf = leaves[j];
                    var img = sprites[leaf.SpriteIndex % spriteCount];
                    int maxDim = Math.Max(1, Math.Max(img.Width, img.Height));
                    float scaleFactor = (baseScale * leaf.Scale) / maxDim;
                    float halfW = img.Width * scaleFactor * 0.5f;
                    float halfH = img.Height * scaleFactor * 0.5f;

                    float exposure = Math.Clamp(0.35f + leaf.OffsetY * 0.16f, 0.35f, 1.0f);
                    float liveSway = MathF.Sin(_elapsedSec * 2.1f + leaf.RelX * 0.09f + j * 1.47f) * windMag * exposure;
                    float liveHover = MathF.Abs(MathF.Cos(_elapsedSec * 1.6f + leaf.RelX * 0.07f + j * 0.91f)) * (windAbs * 0.55f) * exposure;
                    float tiltY = leaf.IsSettling
                        ? (0.76f + 0.24f * MathF.Abs(MathF.Cos(leaf.Rotation * 1.25f + _elapsedSec * 3.0f)))
                        : (0.90f + 0.10f * MathF.Cos(liveSway * 3.5f));

                    float lx = s.Left + leaf.RelX;
                    float ly = s.Top - (leaf.OffsetY + liveHover) - halfH * 0.36f + 1.0f;
                    byte alpha = (byte)Math.Clamp((int)MathF.Round(_opacity * (leaf.Alpha / 255f) * surfaceFade * 255f), 0, 255);
                    if (alpha < 2) continue;

                    byte depthShade = (byte)Math.Clamp(212 + (int)(MathF.Min(leaf.OffsetY, 8f) * 5.2f), 212, 255);
                    var tinted = new SKColor(depthShade, depthShade, depthShade, alpha);

                    canvas.Save();
                    canvas.Translate(lx, ly);
                    canvas.RotateRadians(leaf.Rotation + liveSway);

                    if (useLeafFilters && filterCount > 0)
                    {
                        paint.Color = tinted;
                        paint.ColorFilter = filters![leaf.PaletteIndex % filterCount];
                    }
                    else
                    {
                        paint.ColorFilter = null;
                        paint.Color = tinted;
                    }

                    canvas.DrawImage(img, new SKRect(-halfW, -halfH * tiltY, halfW, halfH * tiltY), NearestSampling, paint);
                    canvas.Restore();
                }

                if (clipped)
                {
                    canvas.Restore();
                }
            }

            paint.ColorFilter = null;
        }

        private void RenderMinecraftSprites(SKCanvas canvas, SKImage[] sprites)
        {
            var paint = _spritePaint!;
            float baseScale = _kind switch
            {
                ParticleKind.Snow => 10.5f * _size,
                ParticleKind.Sakura => 11.0f * _size,
                ParticleKind.Leaves => 15.5f * _size,
                _ => 12.0f * _size
            };

            bool useLeafFilters = _kind == ParticleKind.Leaves && _leafPaletteFilters is { Length: > 0 };
            bool isSnow = _kind == ParticleKind.Snow;
            bool includeDynamicSprites = _snowPhysicsEnabled && !isSnow && IsWeatherPhysicsKind(_kind);
            int spriteCount = sprites.Length;
            int renderLimit = includeDynamicSprites ? TotalParticleSlots : _count;

            for (int i = 0; i < renderLimit; i++)
            {
                if (i >= _count && i < MaxParticles) continue;
                ref readonly var p = ref _items[i];
                if (i >= MaxParticles && (!p.IsActive || p.IsChunk)) continue;

                byte a = (byte)Math.Clamp((int)MathF.Round(_opacity * p.AlphaScale * 255f), 0, 255);
                if (a < 2) continue;

                var img = sprites[p.SpriteIndex % spriteCount];
                int maxDim = Math.Max(1, Math.Max(img.Width, img.Height));
                float scaleFactor = (baseScale * p.SizeScale) / maxDim;
                float halfW = img.Width * scaleFactor * 0.5f;
                float halfH = img.Height * scaleFactor * 0.5f;

                if (isSnow && _snowEvenSettlingEnabled && _snowPhysicsEnabled)
                {
                    a = (byte)(a * (1 - p.Occlusion));
                    if (a < 2) continue;
                }

                canvas.Save();
                canvas.Translate(p.X, p.Y);
                if (!isSnow)
                {
                    canvas.RotateRadians(p.Angle);
                }

                if (useLeafFilters)
                {
                    var filters = _leafPaletteFilters!;
                    paint.Color = SKColors.White.WithAlpha(a);
                    paint.ColorFilter = filters[p.PaletteIndex % filters.Length];
                }
                else
                {
                    paint.ColorFilter = null;
                    paint.Color = isSnow
                        ? SnowColors[p.PaletteIndex % SnowColors.Length].WithAlpha(a)
                        : SKColors.White.WithAlpha(a);
                }

                canvas.DrawImage(img, new SKRect(-halfW, -halfH, halfW, halfH), NearestSampling, paint);
                canvas.Restore();
            }

            paint.ColorFilter = null;
        }

        // A passing flake keeps its trajectory but disappears behind the card face.
        private bool BehindSurface(float x, float y)
        {
            foreach (var surface in _visibleSurfaces)
            {
                if (surface.IsSynthetic || x < surface.Left || x > surface.Right ||
                    y < surface.Top || y > surface.Bottom) continue;
                if (surface.HasClipRect && (x < surface.ClipLeft || x > surface.ClipRight ||
                    y < surface.ClipTop || y > surface.ClipBottom)) continue;
                return true;
            }
            return false;
        }

        private void RenderCustomImages(SKCanvas canvas)
        {
            if (_customImage == null || _spritePaint == null) return;
            var paint = _spritePaint;
            paint.ColorFilter = null;

            float baseDim = 24.0f * _size;
            float aspect = _customImage.Width > 0 ? (float)_customImage.Height / _customImage.Width : 1.0f;

            for (int i = 0; i < _count; i++)
            {
                ref readonly var p = ref _items[i];
                byte a = (byte)Math.Clamp((int)MathF.Round(_opacity * p.AlphaScale * 255f), 0, 255);
                if (a < 2) continue;

                float halfW = (baseDim * p.SizeScale) * 0.5f;
                float halfH = halfW * aspect;

                canvas.Save();
                canvas.Translate(p.X, p.Y);
                canvas.RotateRadians(p.Angle);

                paint.Color = SKColors.White.WithAlpha(a);
                canvas.DrawImage(_customImage, new SKRect(-halfW, -halfH, halfW, halfH), NearestSampling, paint);

                canvas.Restore();
            }
        }
    }
}
