using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private void StepParticlesSimple(float dt)
        {
            float baseFall = _kind switch
            {
                ParticleKind.Snow => 44.0f,
                ParticleKind.Sakura => 52.0f,
                ParticleKind.Leaves => 58.0f,
                ParticleKind.Custom => 54.0f,
                _ => 48.0f
            };

            float windPx = _wind * 65.0f;
            float margin = 42.0f;

            for (int i = 0; i < _count; i++)
            {
                ref var p = ref _items[i];
                float vy = baseFall * _speed * p.SpeedScale;
                float sway = MathF.Sin(_elapsedSec * p.SwayFreq + p.Phase) * p.SwayAmp * (_kind == ParticleKind.Snow ? 0.6f : 1.0f);
                float vx = windPx * p.SpeedScale + sway;

                p.X += vx * dt;
                p.Y += vy * dt;
                p.Angle += p.SpinRate * dt;

                if (p.Y > _height + margin)
                {
                    p.LandingSeed = unchecked(p.LandingSeed + 0x9e3779b9u);
                    p.Y = -margin * (0.6f + (float)_rng.NextDouble() * 0.8f);
                    p.X = (float)_rng.NextDouble() * _width;
                }

                if (p.X < -margin)
                    p.X = _width + margin;
                else if (p.X > _width + margin)
                    p.X = -margin;
            }

            if (_kind == ParticleKind.Snow && _snowHoverPopEnabled)
            {
                _suppressCursorStepThisFrame = false;
                UpdateCursorKinematics(dt);
                StepSnowHoverPops(dt, margin);
            }
        }

        private void StepSnowWithPhysics(float dt, long nowTicks)
        {
            if (_tabTransitionGraceSec > 0f)
                _tabTransitionGraceSec = MathF.Max(0f, _tabTransitionGraceSec - dt);

            SyncSurfacesFromBridge(_activePageKey);
            EnsureBottomEdgeSurfaceSync();

            foreach (var surface in _visibleSurfaces)
                surface.FadeOpacity = MathF.Min(1, surface.FadeOpacity + dt / 0.10f);

            _suppressCursorStepThisFrame = false;
            UpdateCursorKinematics(dt);

            bool clearingToolActive = _isRmbClearing && _cursorActive && !_isModalOccluded;

            if (clearingToolActive && !_suppressCursorStepThisFrame)
            {
                if (_cursorPixelMax > 0f)
                {
                    Array.Clear(_cursorPixelSnow);
                    _cursorPixelMax = 0f;
                }

                float segStartX = _hasPrevCursor ? _prevCursorX : _cursorX;
                float segStartY = _hasPrevCursor ? _prevCursorY : _cursorY;
                ClearDriftsAlongCursorSegment(segStartX, segStartY, _cursorX, _cursorY, dt);
            }
            else if (_snowCursorInteractionEnabled && !_suppressCursorStepThisFrame && !_isModalOccluded && _cursorActive)
            {
                if (_kind == ParticleKind.Snow)
                    UpdateCursorSnowShedding(dt);

                if (_hasPrevCursor)
                {
                    float moveDistSq = (_cursorX - _prevCursorX) * (_cursorX - _prevCursorX)
                                     + (_cursorY - _prevCursorY) * (_cursorY - _prevCursorY);
                    if (moveDistSq > 0.36f)
                    {
                        BrushDriftsAlongCursorSegment(_prevCursorX, _prevCursorY, _cursorX, _cursorY);
                    }
                }
            }

            float baseFall = _kind switch
            {
                ParticleKind.Sakura => 52.0f,
                ParticleKind.Leaves => 58.0f,
                _ => 44.0f
            };
            float windPx = _wind * 65.0f;
            float margin = 42.0f;
            float drag = MathF.Exp(-3.4f * dt);
            float cursorSpeedSq = _cursorVx * _cursorVx + _cursorVy * _cursorVy;
            float wakeThresholdSq = _kind == ParticleKind.Snow ? 3000f : 180f;
            bool snowWakeAllowed = _kind != ParticleKind.Snow || _snowCursorWakeEnabled;
            bool hasCursorWake = !clearingToolActive && !_suppressCursorStepThisFrame && _snowCursorInteractionEnabled && snowWakeAllowed && _cursorActive && cursorSpeedSq > wakeThresholdSq;
            bool canLandOnCursor = !clearingToolActive && _kind == ParticleKind.Snow && !_suppressCursorStepThisFrame && _snowCursorInteractionEnabled && _snowCursorWakeEnabled && _cursorActive && !_isModalOccluded && cursorSpeedSq < (420f * 420f);

            // Step ambient particles
            for (int i = 0; i < _count; i++)
            {
                ref var flake = ref _items[i];
                StepSingleSnowflake(ref flake, dt, baseFall, windPx, margin, drag, hasCursorWake, canLandOnCursor);
            }

            // Step dynamic brushed/shed weather particles
            for (int i = MaxParticles; i < TotalParticleSlots; i++)
            {
                if (!_items[i].IsActive) continue;
                StepSingleSnowflake(ref _items[i], dt, baseFall * 1.05f, windPx * 0.45f, margin, drag, hasCursorWake, canLandOnCursor);
            }

            if (_kind == ParticleKind.Snow && _snowHoverPopEnabled)
            {
                StepSnowHoverPops(dt, margin);
            }

            if (_kind is ParticleKind.Leaves or ParticleKind.Sakura)
            {
                StepSettledLeaves(dt);
            }

            // Relax slopes on modified visible surfaces
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (s.NeedsRelaxation)
                {
                    RelaxSurface(s);
                }
            }

            // Debounced disk persistence (~2.5s)
            if (_snowPersistenceEnabled && _persistenceDirty && Stopwatch.GetElapsedTime(_lastSaveTicks, nowTicks).TotalSeconds >= 2.5)
            {
                TriggerBackgroundPersistenceSave(nowTicks);
            }
        }

        private void StepSingleSnowflake(
            ref ParticleItem p,
            float dt,
            float baseFall,
            float windPx,
            float margin,
            float drag,
            bool hasCursorWake,
            bool canLandOnCursor)
        {
            p.PrevY = p.Y;
            if (p.Cooldown > 0f)
                p.Cooldown = MathF.Max(0f, p.Cooldown - dt);

            if (p.FadeRate > 0f)
            {
                p.AlphaScale -= p.FadeRate * dt;
                if (p.AlphaScale <= 0.015f)
                {
                    p.IsActive = false;
                    return;
                }
            }

            bool isLeafOrSakura = _kind is ParticleKind.Leaves or ParticleKind.Sakura;

            // Air drag on extra impulse velocity + gravity for ballistic flung snow / light fluttering leaves
            if (p.IsDynamic)
            {
                if (p.IsChunk)
                {
                    p.Vx *= MathF.Exp(-2.25f * dt);
                    p.Vy += 265.0f * dt;
                    p.Vy *= MathF.Exp(-1.25f * dt);
                    p.Vy = Math.Clamp(p.Vy, -340f, 310f);
                }
                else if (isLeafOrSakura)
                {
                    float g = _kind == ParticleKind.Sakura ? 68.0f : 86.0f;
                    p.Vx *= MathF.Exp(-2.3f * dt);
                    p.Vy += g * dt;
                    p.Vy *= MathF.Exp(-2.1f * dt);
                    p.Vy = Math.Clamp(p.Vy, -280f, 220f);
                }
                else
                {
                    p.Vx *= drag;
                    p.Vy += 165.0f * dt;
                    p.Vy *= MathF.Exp(-1.85f * dt);
                    p.Vy = Math.Clamp(p.Vy, -260f, 220f);
                }
                p.Angle += p.SpinRate * dt;
            }
            else
            {
                if (isLeafOrSakura)
                {
                    float leafDrag = MathF.Exp(-1.45f * dt);
                    p.Vx *= leafDrag;
                    p.Vy *= leafDrag;
                    p.Angle += p.SpinRate * dt;
                }
                else
                {
                    p.Vx *= drag;
                    p.Vy *= drag;
                }
            }

            // Cursor airwake
            float wakeRadius = isLeafOrSakura ? 68.0f : AirwakeRadiusPx;
            if (hasCursorWake)
            {
                float dx = p.X - _cursorX;
                float dy = p.Y - _cursorY;
                float distSq = dx * dx + dy * dy;
                if (distSq < wakeRadius * wakeRadius && distSq > 1f)
                {
                    float dist = MathF.Sqrt(distSq);
                    float w = 1.0f - (dist / wakeRadius);
                    float w2 = w * w;
                    float invD = 1.0f / dist;
                    float radialX = dx * invD;
                    float radialY = dy * invD;
                    float cross = radialX * _cursorVy - radialY * _cursorVx;
                    float swirlSign = cross >= 0f ? 1f : -1f;
                    float swirlMag = MathF.Min(240f, MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy) * 0.35f);
                    float wakeScale = p.IsChunk ? 0.22f : (isLeafOrSakura ? 1.45f : 1.0f);

                    p.Vx += (_cursorVx * 0.50f * w2 + radialX * 85f * w2 - radialY * swirlSign * swirlMag * w2) * dt * 8.0f * wakeScale;
                    p.Vy += (_cursorVy * 0.38f * w2 + radialY * 65f * w2 + radialX * swirlSign * swirlMag * w2) * dt * 8.0f * wakeScale;
                    if (isLeafOrSakura)
                    {
                        p.SpinRate = Math.Clamp(p.SpinRate + swirlSign * w2 * 9.0f * dt, -6.5f, 6.5f);
                    }

                    p.Vx = Math.Clamp(p.Vx, -380f, 380f);
                    p.Vy = Math.Clamp(p.Vy, -340f, 440f);
                }
            }

            // Direct physical cursor deflection for falling leaves & sakura even when cursor moves slowly or sits still
            if (isLeafOrSakura && _snowCursorInteractionEnabled && _cursorActive && !_isModalOccluded)
            {
                float cdx = p.X - (_cursorX + 5.0f);
                float cdy = p.Y - (_cursorY + 6.5f);
                float cDistSq = cdx * cdx + cdy * cdy;
                const float contactR = 15.0f;
                if (cDistSq < contactR * contactR)
                {
                    float dist = MathF.Sqrt(cDistSq);
                    float nx, ny;
                    if (dist > 0.001f)
                    {
                        nx = cdx / dist;
                        ny = cdy / dist;
                    }
                    else
                    {
                        nx = p.X >= _cursorX + 5.0f ? 1f : -1f;
                        ny = -0.35f;
                    }

                    float overlap = contactR - dist;
                    float cSpeed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);
                    bool nearFloor = HasUnderlyingSurface(p.X, p.Y, 16f, out float floorTopY);
                    float nextX = p.X + nx * overlap * 0.55f;
                    float nextY = p.Y + ny * overlap * 0.25f;
                    if (nearFloor)
                    {
                        nextY = MathF.Min(nextY, floorTopY - 1.5f);
                        float sideDir = MathF.Abs(nx) > 0.22f ? MathF.Sign(nx) : (p.X >= _cursorX + 5.0f ? 1f : -1f);
                        p.Vx = Math.Clamp(p.Vx + sideDir * (56f + cSpeed * 0.18f) * dt * 12f + _cursorVx * 0.18f, -340f, 340f);
                        p.Vy = Math.Clamp(p.Vy - (22f + MathF.Abs(_cursorVy) * 0.08f) * dt * 12f, -260f, 120f);
                    }
                    else
                    {
                        p.Vx = Math.Clamp(p.Vx + nx * (48f + cSpeed * 0.14f) * dt * 12f + _cursorVx * 0.16f, -340f, 340f);
                        p.Vy = Math.Clamp(p.Vy + (ny * 26f - 28f) * dt * 12f + _cursorVy * 0.12f, -290f, 320f);
                    }
                    p.X = nextX;
                    p.Y = nextY;
                    p.SpinRate = Math.Clamp(p.SpinRate + (nx >= 0f ? 1f : -1f) * 3.8f * dt * 8f, -6.8f, 6.8f);
                }
            }

            float ambientVy = baseFall * _speed * p.SpeedScale;
            float swayScale = isLeafOrSakura ? (p.IsDynamic ? 1.25f : 1.0f) : 0.6f;
            float sway = MathF.Sin(_elapsedSec * p.SwayFreq + p.Phase) * p.SwayAmp * swayScale;
            float ambientVx = windPx * p.SpeedScale + sway;

            float totalVx = (p.IsChunk ? ambientVx * 0.35f : ambientVx) + p.Vx;
            float totalVy = (p.IsChunk ? ambientVy * 0.28f : (isLeafOrSakura && p.IsDynamic ? ambientVy * 0.72f : ambientVy)) + p.Vy;

            p.X += totalVx * dt;
            p.Y += totalVy * dt;

            // Accumulate gently onto cursor cap when cursor is still or moving slowly
            if (canLandOnCursor && p.Cooldown <= 0f && totalVy > 4f)
            {
                if (TryDepositOnCursor(ref p))
                {
                    if (p.IsDynamic)
                    {
                        p.IsActive = false;
                        return;
                    }
                    RespawnAmbientTop(ref p, margin);
                    return;
                }
            }

            // Surface landing & anti-tunneling collision (synthetic bottom floor never bypasses even during cooldown)
            if (!_isModalOccluded && _visibleSurfaces.Count > 0 && (totalVy > 4f || HasSolidPenetration(p.X, p.Y)))
            {
                if (TryCollideAndDeposit(ref p, totalVx, totalVy))
                {
                    if (p.IsDynamic)
                    {
                        p.IsActive = false;
                        return;
                    }
                    RespawnAmbientTop(ref p, margin);
                    return;
                }
            }

            ClampParticleAboveSyntheticFloor(ref p);

            if (p.Y > _height + margin)
            {
                if (p.IsDynamic)
                {
                    // Preserve displaced snow mass when bottom accumulation is disabled by recycling it as falling snow
                    if (p.IsChunk && p.Mass > 0.02f)
                    {
                        p.Y = -margin * 0.4f;
                        p.PrevY = p.Y;
                        p.Vx *= 0.25f;
                        p.Vy = 12f;
                        p.Cooldown = 0f;
                        p.IsChunk = false;
                        return;
                    }
                    p.IsActive = false;
                    return;
                }
                RespawnAmbientTop(ref p, margin);
            }
            else if (p.Y < -margin * 2.5f && p.IsDynamic)
            {
                if (p.IsChunk && p.Mass > 0.02f)
                {
                    p.Y = 2f;
                    p.PrevY = p.Y;
                    p.Vy = MathF.Max(10f, MathF.Abs(p.Vy) * 0.25f);
                }
                else
                {
                    p.IsActive = false;
                }
                return;
            }

            if (p.X < -margin)
            {
                if (p.IsDynamic)
                {
                    if (p.IsChunk && p.Mass > 0.02f)
                    {
                        p.X = 2f;
                        p.Vx = MathF.Abs(p.Vx) * 0.35f;
                    }
                    else
                    {
                        p.IsActive = false;
                    }
                }
                else p.X = _width + margin;
            }
            else if (p.X > _width + margin)
            {
                if (p.IsDynamic)
                {
                    if (p.IsChunk && p.Mass > 0.02f)
                    {
                        p.X = MathF.Max(2f, _width - 2f);
                        p.Vx = -MathF.Abs(p.Vx) * 0.35f;
                    }
                    else
                    {
                        p.IsActive = false;
                    }
                }
                else p.X = -margin;
            }
        }

        private void RespawnAmbientTop(ref ParticleItem p, float margin)
        {
            p.LandingTarget = null;
            // Recycled slots represent new flakes, not an eternally repeated route.
            p.LandingSeed = unchecked(p.LandingSeed + 0x9e3779b9u);
            p.Y = -margin * (0.6f + (float)_rng.NextDouble() * 0.8f);
            p.PrevY = p.Y;
            p.X = (float)_rng.NextDouble() * MathF.Max(1f, _width);
            p.Vx = 0f;
            p.Vy = 0f;
            p.Cooldown = 0f;
            p.Mass = 1.0f;
        }

        private void StepSnowHoverPops(float dt, float margin)
        {
            // Advance active pixel pop shards (O(1) skip when idle)
            if (_activePopShards > 0)
            {
                int remaining = _activePopShards;
                for (int i = 0; i < MaxPixelPopShards && remaining > 0; i++)
                {
                    ref var s = ref _popShards[i];
                    if (!s.IsActive) continue;
                    remaining--;
                    s.Life -= dt;
                    if (s.Life <= 0f)
                    {
                        s.IsActive = false;
                        _activePopShards--;
                        continue;
                    }
                    s.Vx *= MathF.Exp(-1.85f * dt);
                    s.Vy = (s.Vy + 34.0f * dt) * MathF.Exp(-1.85f * dt);
                    s.X += s.Vx * dt;
                    s.Y += s.Vy * dt;
                }
            }

            if (!_cursorActive || _isModalOccluded || _suppressCursorStepThisFrame)
                return;

            float ax = _hasPrevCursor ? _prevCursorX : _cursorX;
            float ay = _hasPrevCursor ? _prevCursorY : _cursorY;
            float bx = _cursorX;
            float by = _cursorY;
            float abx = bx - ax;
            float aby = by - ay;
            float abLenSq = abx * abx + aby * aby;

            for (int i = 0; i < _count; i++)
            {
                ref var p = ref _items[i];
                if (p.IsDynamic || p.Y < -4f || p.Y > _height + 4f)
                    continue;

                float hitR = MathF.Max(10.5f, 8.2f * _size * p.SizeScale);
                float distSq;
                if (abLenSq > 0.25f)
                {
                    float t = Math.Clamp(((p.X - ax) * abx + (p.Y - ay) * aby) / abLenSq, 0f, 1f);
                    float cx = ax + abx * t;
                    float cy = ay + aby * t;
                    float dx = p.X - cx;
                    float dy = p.Y - cy;
                    distSq = dx * dx + dy * dy;
                }
                else
                {
                    float dx = p.X - bx;
                    float dy = p.Y - by;
                    distSq = dx * dx + dy * dy;
                }

                if (distSq <= hitR * hitR)
                {
                    SpawnSnowPixelPop(p.X, p.Y, p.SizeScale);
                    RespawnAmbientTop(ref p, margin);
                }
            }
        }

        private void SpawnSnowPixelPop(float x, float y, float sizeScale)
        {
            float baseSize = Math.Clamp(2.0f * _size * (0.85f + 0.3f * sizeScale), 2.0f, 4.0f);
            float baseAngle = (float)(_rng.NextDouble() * Math.PI * 2.0);
            const int count = 16;
            const float step = MathF.PI * 2.0f / count;

            // Organic radial burst: irregular angles, varied speeds, sizes, and lifetimes
            for (int k = 0; k < count; k++)
            {
                float angleJitter = ((float)_rng.NextDouble() - 0.5f) * step * 0.85f;
                float angle = baseAngle + k * step + angleJitter;

                // Spread speeds naturally so some shards drift near the center and others fly wide
                float r = (float)_rng.NextDouble();
                float speed = 22f + r * r * 78f + (float)_rng.NextDouble() * 14f;
                float spawnDist = 1.0f + (float)_rng.NextDouble() * 4.5f;

                ref var s = ref _popShards[_nextPopShard];
                _nextPopShard = (_nextPopShard + 1) % MaxPixelPopShards;
                if (!s.IsActive) _activePopShards++;

                s.X = x + MathF.Cos(angle) * spawnDist;
                s.Y = y + MathF.Sin(angle) * spawnDist;
                s.Vx = MathF.Cos(angle) * speed;
                s.Vy = MathF.Sin(angle) * speed - ((float)_rng.NextDouble() * 10f - 2f);
                s.SizePx = r > 0.55f ? baseSize : (r > 0.22f ? MathF.Max(2.0f, baseSize - 0.5f) : 2.0f);
                s.MaxLife = 0.44f + (float)_rng.NextDouble() * 0.52f;
                s.Life = s.MaxLife;
                s.Shade = (byte)_rng.Next(0, 3);
                s.IsActive = true;
            }
        }

        private bool HasUnderlyingSurface(float x, float y, float maxDistPx, out float topY)
        {
            topY = float.MaxValue;
            bool found = false;
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (x < s.Left || x > s.Right) continue;
                if (s.HasClipRect && (s.Top < s.ClipTop - 1.5f || s.Top > s.ClipBottom + 1.5f)) continue;
                if (y <= s.Top + 2f && s.Top - y <= maxDistPx && s.Top < topY)
                {
                    topY = s.Top;
                    found = true;
                }
            }
            return found;
        }

        private bool HasSolidPenetration(float x, float y)
        {
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (!s.IsSynthetic) continue;
                if (x >= s.Left && x <= s.Right && y >= s.Top - 0.5f)
                    return true;
            }
            return false;
        }

        private float ClampAboveSyntheticFloor(float x, float y)
        {
            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (!s.IsSynthetic) continue;
                if (x >= s.Left && x <= s.Right && y > s.Top - 2.5f)
                    return s.Top - 2.5f;
            }
            return y;
        }

        private void ClampParticleAboveSyntheticFloor(ref ParticleItem p)
        {
            if (_isModalOccluded || _visibleSurfaces.Count == 0)
                return;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (!s.IsSynthetic) continue;
                if (p.X < s.Left || p.X > s.Right)
                    continue;

                if (p.Y > s.Top + 0.25f)
                {
                    p.Y = s.Top + 0.25f;
                    p.PrevY = MathF.Min(p.PrevY, s.Top);
                    if (p.Vy > 0f) p.Vy = 0f;
                }
            }
        }


        // Pick once per descent among edges actually reachable from this column.
        // A fixed pass chance at every edge gives lower rows exponentially less snow.
        internal static DriftSurface ChooseLandingTarget(DriftSurface current, List<DriftSurface> visible,
            float x, float viewportHeight, uint seed, DriftSurface? previous)
        {
            if (previous != null && CanReach(previous, current.Top, x, viewportHeight))
                return previous;
            var best = current;
            uint bestRank = Rank(seed, current.SurfaceIdHash);
            foreach (var s in visible)
            {
                if (ReferenceEquals(s, current) || !CanReach(s, current.Top, x, viewportHeight)) continue;
                uint rank = Rank(seed, s.SurfaceIdHash);
                if (rank < bestRank) { best = s; bestRank = rank; }
            }
            return best;

            static bool CanReach(DriftSurface s, float from, float x, float height)
            {
                float inset = s.IsSynthetic ? 0 : 2;
                return s.IsVisibleInFrame && s.CellCount > 0 && s.Top >= from && s.Top < height &&
                    x >= s.Left + inset && x <= s.Right - inset &&
                    (!s.HasClipRect || (x >= s.ClipLeft && x <= s.ClipRight &&
                     s.Top >= s.ClipTop - 1.5f && s.Top <= s.ClipBottom + 1.5f));
            }
            static uint Rank(uint seed, int id)
            {
                uint v = seed ^ unchecked((uint)id);
                v ^= v >> 16; v = unchecked(v * 0x7feb352du);
                v ^= v >> 15; v = unchecked(v * 0x846ca68bu);
                return v ^ (v >> 16);
            }
        }

        private bool TryCollideAndDeposit(ref ParticleItem p, float totalVx, float totalVy)
        {
            bool isLeafOrSakura = _kind is ParticleKind.Leaves or ParticleKind.Sakura;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (p.Cooldown > 0f && !s.IsSynthetic)
                    continue;

                float visLeft = s.IsSynthetic ? s.Left : (s.Left + 2f);
                float visRight = s.IsSynthetic ? s.Right : (s.Right - 2f);
                if (s.HasClipRect)
                {
                    visLeft = MathF.Max(visLeft, s.ClipLeft);
                    visRight = MathF.Min(visRight, s.ClipRight);
                    if (s.Top < s.ClipTop - 1.5f || s.Top > s.ClipBottom + 1.5f)
                        continue;
                }

                if (p.X < visLeft || p.X > visRight)
                    continue;

                if (s.CellCount <= 0)
                    continue;

                if (isLeafOrSakura)
                {
                    if (TryCollideAndDepositLeaf(s, ref p, totalVx, totalVy))
                        return true;
                    continue;
                }

                int cell = Math.Clamp((int)((p.X - s.Left) / CellWidthPx), 0, s.CellCount - 1);
                float curDriftH = s.Heights != null ? s.Heights[cell] : 0f;
                float hitY = s.IsSynthetic
                    ? MathF.Min(s.Top - 0.5f, s.Top - curDriftH + 0.5f)
                    : (s.Top - curDriftH + 1.5f);
                float prevLimit = s.IsSynthetic ? s.Top + 48.0f : ((p.IsDynamic && p.IsChunk) ? s.Top + 20.0f : s.Top + 10.0f);

                if (p.PrevY <= prevLimit && p.Y >= hitY)
                {
                    if (_snowEvenSettlingEnabled && _kind == ParticleKind.Snow && !p.IsDynamic && !s.IsSynthetic)
                    {
                        p.LandingTarget = ChooseLandingTarget(s, _visibleSurfaces, p.X, _height, p.LandingSeed, p.LandingTarget);
                        if (!ReferenceEquals(p.LandingTarget, s)) continue;
                    }

                    // Purely visual snow dust vanishes softly upon landing without distorting drift volume
                    if (p.IsDynamic && p.Mass <= 0.01f)
                        return true;

                    float totalVolume = p.IsChunk
                        ? BaseSnowDeposit * Math.Clamp(p.Mass, 0.35f, 1.85f)
                        : BaseSnowDeposit * _snowAccumulationRate * Math.Clamp(p.Mass, 0.18f, 1.8f)
                            * (0.95f + 0.35f * p.SizeScale)
                            * Math.Clamp(_size, 0.5f, 1.8f);

                    if (DepositGaussian(s, cell, totalVolume))
                    {
                        s.NeedsRelaxation = true;
                        RelaxLocal(s, cell);
                        _persistenceDirty = true;
                        return true;
                    }

                    return s.IsSynthetic;
                }
            }

            return false;
        }

        private float GetLeafSpriteHalfHeight(byte spriteIndex, float sizeScale)
        {
            float baseScale = _kind == ParticleKind.Sakura ? 11.0f * _size : 15.5f * _size;
            var sprites = _spriteImages;
            if (sprites == null || sprites.Length == 0)
                return baseScale * sizeScale * 0.5f;

            var img = sprites[spriteIndex % sprites.Length];
            int maxDim = Math.Max(1, Math.Max(img.Width, img.Height));
            return img.Height * ((baseScale * sizeScale) / maxDim) * 0.5f;
        }

        private bool TryCollideAndDepositLeaf(DriftSurface s, ref ParticleItem p, float totalVx, float totalVy)
        {
            float cornerPadL = MathF.Max(3.0f, s.CornerRadiusLeft * 0.35f);
            float cornerPadR = MathF.Max(3.0f, s.CornerRadiusRight * 0.35f);
            float relX = p.X - s.Left;
            if (!s.IsSynthetic && (relX < cornerPadL - 1.5f || relX > s.Width - cornerPadR + 1.5f))
                return false;

            var limits = GetLeafPileLimits(s, _kind);
            var leaves = s.Leaves;
            float stackTopY = limits.StackTop(leaves, leaves?.Count ?? 0, relX, out int neighbors);
            float halfH = GetLeafSpriteHalfHeight(p.SpriteIndex, p.SizeScale);
            float restAnchorOffset = halfH * 0.36f - 1.0f;
            float hitCenterY = s.Top - stackTopY - restAnchorOffset;
            float effectiveHitY = s.IsSynthetic ? MathF.Min(hitCenterY - 0.5f, s.Top - 0.5f) : (hitCenterY - 0.5f);
            float prevLimit = s.IsSynthetic ? s.Top + 48.0f : hitCenterY + 9.0f;
            if (p.PrevY > prevLimit || p.Y < effectiveHitY)
                return false;

            if (_snowEvenSettlingEnabled && !p.IsDynamic && !s.IsSynthetic)
            {
                p.LandingTarget = ChooseLandingTarget(s, _visibleSurfaces, p.X, _height, p.LandingSeed, p.LandingTarget);
                if (!ReferenceEquals(p.LandingTarget, s)) return false;
            }

            // Respect lower accumulation rate cleanly without splitting 1 leaf into fragments
            if (!p.IsDynamic && _snowAccumulationRate < 0.99f && _rng.NextDouble() > _snowAccumulationRate)
            {
                if (s.IsSynthetic)
                    return true;
                p.Cooldown = 0.05f;
                return false;
            }

            if (!limits.HasRoom(leaves?.Count ?? 0, neighbors, stackTopY, p.SizeScale))
            {
                if (ReferenceEquals(p.LandingTarget, s)) p.LandingTarget = null;
                // Full platform: continue falling toward lower levels. The floor
                // recycles the particle rather than growing an endless dense strip.
                return s.IsSynthetic;
            }
            s.Leaves ??= new List<SettledLeaf>(32);
            // Capture exact falling pose/opacity on contact and smoothly settle with natural bounce & glide
            float currentAngle = MathF.IEEERemainder(p.Angle, MathF.PI * 2.0f);
            float baseHoriz = MathF.Abs(currentAngle) > MathF.PI * 0.5f
                ? (currentAngle >= 0f ? MathF.PI : -MathF.PI)
                : 0f;
            float targetRotation = baseHoriz + Math.Clamp((currentAngle - baseHoriz) * 0.34f, -0.52f, 0.52f);
            float targetOffsetY = MathF.Min(limits.MaxOffset(p.SizeScale), stackTopY + (float)_rng.NextDouble() * 0.35f);
            float startOffsetY = Math.Clamp(s.Top - restAnchorOffset - p.Y, targetOffsetY, MathF.Min(targetOffsetY + 5f, limits.MaxOffset(p.SizeScale)));

            s.Leaves.Add(new SettledLeaf
            {
                RelX = Math.Clamp(relX, cornerPadL, MathF.Max(cornerPadL, s.Width - cornerPadR)),
                OffsetY = startOffsetY,
                Rotation = currentAngle,
                Scale = p.SizeScale,
                SpriteIndex = p.SpriteIndex,
                PaletteIndex = p.PaletteIndex,
                Alpha = (byte)Math.Clamp((int)MathF.Round(p.AlphaScale * 255f), 40, 255),
                Vx = Math.Clamp(totalVx * 0.56f, -105f, 105f),
                Vy = -Math.Clamp(totalVy * 0.14f, 4f, 18f),
                AngularVel = Math.Clamp(p.SpinRate * 0.48f, -5.8f, 5.8f),
                TargetOffsetY = targetOffsetY,
                TargetRotation = targetRotation,
                IsSettling = true
            });

            _persistenceDirty = true;
            return true;
        }

        private void StepSettledLeaves(float dt)
        {
            float cursorSpeedSq = _cursorVx * _cursorVx + _cursorVy * _cursorVy;
            bool cursorRustle = _snowCursorInteractionEnabled && _cursorActive && !_isModalOccluded && cursorSpeedSq > 45f * 45f;
            float cursorSpeed = cursorRustle ? MathF.Sqrt(cursorSpeedSq) : 0f;
            float windAbs = MathF.Abs(_wind);
            bool windActive = windAbs > 0.08f;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                var leaves = s.Leaves;
                if (leaves == null || leaves.Count == 0)
                    continue;

                float cornerPadL = MathF.Max(3.0f, s.CornerRadiusLeft * 0.35f);
                float cornerPadR = MathF.Max(3.0f, s.CornerRadiusRight * 0.35f);
                float maxRelX = MathF.Max(cornerPadL, s.Width - cornerPadR);
                if (s.LeafLayoutDirty) ReflowLeafPile(s, _kind, snap: true);
                if (leaves.Count == 0) continue;
                var limits = GetLeafPileLimits(s, _kind);
                bool layoutChanged = false;
                float maxStack = 0f;
                if (cursorRustle)
                {
                    for (int k = 0; k < leaves.Count; k++)
                    {
                        if (leaves[k].OffsetY > maxStack) maxStack = leaves[k].OffsetY;
                    }
                }
                bool surfaceNearCursor = cursorRustle
                    && _cursorX >= s.Left - 48f && _cursorX <= s.Right + 48f
                    && _cursorY >= s.Top - maxStack - 48f && _cursorY <= s.Top + 32f;

                // Occasional ambient breeze gust stirs exposed settled leaves naturally
                if (windActive && _rng.NextDouble() < dt * (1.2f + windAbs * 6.5f))
                {
                    int idx = _rng.Next(leaves.Count);
                    var gustLeaf = leaves[idx];
                    if (gustLeaf.OffsetY >= 0.4f || _rng.NextDouble() < 0.35)
                    {
                        float dir = MathF.Sign(_wind);
                        gustLeaf.Vx = Math.Clamp(gustLeaf.Vx + dir * (16f + (float)_rng.NextDouble() * 26f) * windAbs, -90f, 90f);
                        gustLeaf.Vy = Math.Clamp(gustLeaf.Vy + (10f + (float)_rng.NextDouble() * 16f) * windAbs, 0f, 34f);
                        gustLeaf.AngularVel = Math.Clamp(gustLeaf.AngularVel + dir * (1.4f + (float)_rng.NextDouble() * 2.2f), -5.0f, 5.0f);
                        gustLeaf.IsSettling = true;
                        leaves[idx] = gustLeaf;
                    }
                }

                for (int j = leaves.Count - 1; j >= 0; j--)
                {
                    var leaf = leaves[j];

                    if (surfaceNearCursor)
                    {
                        float wx = s.Left + leaf.RelX;
                        float wy = s.Top - leaf.OffsetY - 2f;
                        float dx = wx - _cursorX;
                        float dy = wy - _cursorY;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < 46f * 46f && d2 > 13f * 13f)
                        {
                            float falloff = 1.0f - MathF.Sqrt(d2) / 46f;
                            float gust = Math.Clamp(cursorSpeed * 0.055f, 8f, 36f) * falloff;
                            leaf.Vx = Math.Clamp(leaf.Vx + MathF.Sign(_cursorVx + (dx >= 0f ? 1f : -1f)) * gust * dt * 11f, -95f, 95f);
                            leaf.Vy = Math.Clamp(leaf.Vy + (8f + falloff * 18f) * dt * 7f, -20f, 36f);
                            leaf.AngularVel = Math.Clamp(leaf.AngularVel + (_cursorVx >= 0f ? 1f : -1f) * 2.6f * falloff * dt * 9f, -5.0f, 5.0f);
                            leaf.IsSettling = true;
                        }
                    }

                    if (!leaf.IsSettling)
                        continue;

                    leaf.RelX += leaf.Vx * dt;
                    leaf.Vx *= MathF.Exp(-6.5f * dt);

                    leaf.Vy -= 165.0f * dt;
                    leaf.OffsetY += leaf.Vy * dt;
                    float maxOffset = limits.MaxOffset(leaf.Scale);
                    if (leaf.OffsetY > maxOffset) { leaf.OffsetY = maxOffset; leaf.Vy = MathF.Min(0f, leaf.Vy); }
                    if (leaf.OffsetY <= leaf.TargetOffsetY)
                    {
                        if (leaf.Vy < -24.0f)
                        {
                            leaf.OffsetY = leaf.TargetOffsetY;
                            leaf.Vy = -leaf.Vy * 0.22f;
                        }
                        else
                        {
                            leaf.OffsetY = leaf.TargetOffsetY;
                            leaf.Vy = 0f;
                        }
                    }

                    float angDiff = leaf.TargetRotation - leaf.Rotation;
                    leaf.AngularVel = (leaf.AngularVel + angDiff * 26.0f * dt) * MathF.Exp(-6.2f * dt);
                    leaf.Rotation = Math.Clamp(leaf.Rotation + leaf.AngularVel * dt, -MathF.PI, MathF.PI);

                    if (!s.IsSynthetic && (leaf.RelX < cornerPadL - 2.0f || leaf.RelX > maxRelX + 2.0f))
                    {
                        float wx = s.Left + leaf.RelX;
                        float wy = s.Top - leaf.OffsetY - 2f;
                        leaves.RemoveAt(j);
                        layoutChanged = true;
                        SpawnDynamicLeafFromSettled(in leaf, wx, MathF.Min(s.Top - 2.5f, wy), leaf.Vx * 0.85f, -18f, cooldown: 0.045f);
                        _persistenceDirty = true;
                        continue;
                    }

                    leaf.RelX = Math.Clamp(leaf.RelX, cornerPadL, maxRelX);
                    if (MathF.Abs(leaf.Vx) < 0.6f
                        && MathF.Abs(leaf.Vy) < 1.0f
                        && MathF.Abs(leaf.OffsetY - leaf.TargetOffsetY) < 0.08f
                        && MathF.Abs(angDiff) < 0.015f
                        && MathF.Abs(leaf.AngularVel) < 0.05f)
                    {
                        leaf.Vx = 0f;
                        leaf.Vy = 0f;
                        leaf.AngularVel = 0f;
                        leaf.OffsetY = leaf.TargetOffsetY;
                        leaf.Rotation = leaf.TargetRotation;
                        leaf.IsSettling = false;
                        layoutChanged = true;
                    }

                    leaves[j] = leaf;
                }
                if (layoutChanged) ReflowLeafPile(s, _kind, snap: false, shedOverflow: true);
            }
        }
    }
}
