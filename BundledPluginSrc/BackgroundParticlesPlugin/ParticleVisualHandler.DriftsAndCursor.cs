using System;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private bool TryDepositOnCursor(ref ParticleItem p)
        {
            float dx = p.X - _cursorX;
            float dy = p.Y - _cursorY;
            if (dx < -1.5f || dx > 12.5f || dy < -2.5f || dy > 12.5f)
                return false;

            int bestSlot = -1;
            float bestDistSq = 2.4f * 2.4f;
            for (int i = 0; i < CursorPixelSlots; i++)
            {
                float sx = CursorSlotOx[i];
                float sy = CursorSlotOy[i] - _cursorPixelSnow[i] * 0.25f;
                float ddx = dx - sx;
                float ddy = dy - sy;
                float d2 = ddx * ddx + ddy * ddy;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestSlot = i;
                }
            }

            if (bestSlot < 0)
                return false;

            if (p.PrevY > _cursorY + CursorSlotOy[bestSlot] + 2.5f)
                return false;

            float rateScale = p.IsChunk ? 1.0f : _snowAccumulationRate;
            float amount = 1.45f * p.Mass * rateScale * Math.Clamp(_size, 0.5f, 1.5f);
            return TryAddSnowToCursorPixel(bestSlot, amount) > 0.001f;
        }

        private float TryAddSnowToCursorPixel(int slot, float totalVolume)
        {
            float addedTotal = 0f;
            float room = MathF.Max(0f, CursorPixelMaxSnow - _cursorPixelSnow[slot]);
            float mainAdd = MathF.Min(room, totalVolume * 0.72f);
            if (mainAdd > 0.001f)
            {
                _cursorPixelSnow[slot] += mainAdd;
                addedTotal += mainAdd;
            }

            // Gentle neighbor bleed along bevel slots (0..11) or left-edge slots (12..15)
            float sideShare = (totalVolume - mainAdd) * 0.5f;
            if (sideShare > 0.001f)
            {
                if (slot < 12)
                {
                    if (slot - 1 >= 0)
                    {
                        float r = MathF.Max(0f, CursorPixelMaxSnow - _cursorPixelSnow[slot - 1]);
                        float a = MathF.Min(r, sideShare);
                        _cursorPixelSnow[slot - 1] += a;
                        addedTotal += a;
                    }
                    if (slot + 1 < 12)
                    {
                        float r = MathF.Max(0f, CursorPixelMaxSnow - _cursorPixelSnow[slot + 1]);
                        float a = MathF.Min(r, sideShare);
                        _cursorPixelSnow[slot + 1] += a;
                        addedTotal += a;
                    }
                }
                else
                {
                    if (slot - 1 >= 12)
                    {
                        float r = MathF.Max(0f, CursorPixelMaxSnow - _cursorPixelSnow[slot - 1]);
                        float a = MathF.Min(r, sideShare);
                        _cursorPixelSnow[slot - 1] += a;
                        addedTotal += a;
                    }
                }
            }

            if (addedTotal > 0.001f)
                RecomputeCursorCapMax();

            return addedTotal;
        }

        private float TryCoatCursorFromDrift(float totalVolume, float moveDir)
        {
            // Distribute scooped drift snow across cursor edge pixels so it coats the cursor silhouette
            float remaining = totalVolume;
            float added = 0f;
            int startSlot = moveDir < 0f ? 12 : 0;

            for (int pass = 0; pass < 3 && remaining > 0.02f; pass++)
            {
                int slot = (startSlot + _rng.Next(0, CursorPixelSlots)) % CursorPixelSlots;
                float hit = TryAddSnowToCursorPixel(slot, remaining * 0.55f);
                if (hit > 0.001f)
                {
                    remaining -= hit;
                    added += hit;
                }
            }

            return added;
        }

        private bool IsSharpCursorFlick(float cursorSpeed)
        {
            return cursorSpeed > 1180f
                || (_cursorAccel > 8800f && cursorSpeed > 480f)
                || _cursorShakeEnergy >= 1.0f;
        }

        private void UpdateCursorSnowShedding(float dt)
        {
            if (_cursorPixelMax <= 0.14f) return;

            float speed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);
            if (!IsSharpCursorFlick(speed))
                return;

            float intensity = MathF.Max(
                (speed - 1100f) / 700f,
                MathF.Max((_cursorAccel - 8500f) / 6000f, _cursorShakeEnergy - 0.85f));
            float shedFrac = Math.Clamp(intensity * 0.45f + 0.18f, 0.18f, 0.68f);

            float massAccum = 0f;
            int spawned = 0;
            int dustSpawned = 0;

            for (int i = 0; i < CursorPixelSlots; i++)
            {
                float h = _cursorPixelSnow[i];
                if (h <= 0.08f) continue;

                float take = h * shedFrac;
                _cursorPixelSnow[i] = h - take < 0.06f ? 0f : h - take;
                massAccum += take;

                if (massAccum >= 0.95f && spawned < 6)
                {
                    float unit = MathF.Min(massAccum, 1.45f);
                    massAccum -= unit;
                    float cx = _cursorX + CursorSlotOx[i];
                    float cy = _cursorY + CursorSlotOy[i];
                    float vx = _cursorVx * 0.40f + ((float)_rng.NextDouble() - 0.5f) * 105f;
                    float vy = MathF.Min(-24f, _cursorVy * 0.24f - 40f - (float)_rng.NextDouble() * 55f);
                    float safeCy = ClampAboveSyntheticFloor(cx, cy);
                    SpawnDynamicSnowflake(cx, safeCy, vx, vy, cooldown: 0.045f, mass: unit / BaseSnowDeposit, isChunk: true, sizeScale: 0.68f + (float)_rng.NextDouble() * 0.25f);
                    spawned++;

                    if (dustSpawned < 2 && _rng.NextDouble() < 0.45)
                    {
                        SpawnDynamicSnowflake(
                            cx,
                            safeCy,
                            vx * 0.72f + ((float)_rng.NextDouble() - 0.5f) * 65f,
                            MathF.Min(-20f, vy - 15f),
                            cooldown: 0.045f,
                            mass: 0.15f,
                            isChunk: false,
                            sizeScale: 0.45f);
                        dustSpawned++;
                    }
                }
            }

            if (massAccum >= 0.35f && spawned < 6)
            {
                float safeCy = ClampAboveSyntheticFloor(_cursorX + 3f, _cursorY + 3f);
                SpawnDynamicSnowflake(
                    _cursorX + 3f,
                    safeCy,
                    _cursorVx * 0.38f + ((float)_rng.NextDouble() - 0.5f) * 85f,
                    MathF.Min(-22f, _cursorVy * 0.22f - 35f),
                    cooldown: 0.045f,
                    mass: Math.Clamp(massAccum / BaseSnowDeposit, 0.32f, 1.1f),
                    isChunk: true,
                    sizeScale: 0.65f);
            }

            if (_cursorShakeEnergy >= 1.0f)
                _cursorShakeEnergy *= 0.45f;

            RecomputeCursorCapMax();
        }

        private void RecomputeCursorCapMax()
        {
            float max = 0f;
            for (int i = 0; i < CursorPixelSlots; i++)
            {
                if (_cursorPixelSnow[i] > max) max = _cursorPixelSnow[i];
            }
            _cursorPixelMax = max;
        }

        private void ClearDriftsAlongCursorSegment(float x0, float y0, float x1, float y1, float dt)
        {
            if (_kind is ParticleKind.Leaves or ParticleKind.Sakura)
            {
                ClearLeavesAlongCursorSegment(x0, y0, x1, y1);
                return;
            }

            float dx = x1 - x0;
            float dy = y1 - y0;
            float cursorSpeed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);
            float moveDirX = cursorSpeed > 18f ? _cursorVx / cursorSpeed : (MathF.Abs(dx) > 0.5f ? MathF.Sign(dx) : 0f);
            float moveDirY = cursorSpeed > 18f ? _cursorVy / cursorSpeed : 0f;
            int burstSpawnBudget = 14;
            int dustSpawnBudget = 8;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                var res = ClearSnowSegment(s, x0, y0, x1, y1, dt, ClearBrushRadiusPx);
                if (!res.Modified)
                    continue;

                _persistenceDirty = true;

                if (burstSpawnBudget <= 0 || res.ClearedMass < 0.12f)
                    continue;

                int chunkCount = Math.Clamp((int)MathF.Ceiling(res.ClearedMass * 0.55f), 1, Math.Min(6, burstSpawnBudget));
                for (int k = 0; k < chunkCount && burstSpawnBudget > 0; k++)
                {
                    float frac = chunkCount == 1 ? 0.5f : (float)k / (chunkCount - 1);
                    float sx = Math.Clamp(x0 + dx * frac + ((float)_rng.NextDouble() - 0.5f) * 18f, s.Left, s.Right);
                    float sy = MathF.Min(s.Top - 2.5f, res.WeightedY + ((float)_rng.NextDouble() - 0.5f) * 8f);
                    sy = ClampAboveSyntheticFloor(sx, sy);

                    float speedBias = Math.Clamp(cursorSpeed * 0.46f, 24f, 340f);
                    float spreadX = ((float)_rng.NextDouble() - 0.5f) * (95f + speedBias * 0.25f);
                    float vx = (cursorSpeed > 25f ? _cursorVx * 0.46f : moveDirX * 70f) + spreadX;
                    float vy = (cursorSpeed > 25f ? moveDirY * speedBias * 0.35f : 0f) - 42f - (float)_rng.NextDouble() * 72f;

                    SpawnDynamicSnowflake(
                        sx,
                        sy,
                        vx,
                        vy,
                        cooldown: 0.25f,
                        mass: 0f,
                        isChunk: true,
                        sizeScale: 0.52f + (float)_rng.NextDouble() * 0.45f,
                        fadeRate: 1.20f + (float)_rng.NextDouble() * 0.65f);
                    burstSpawnBudget--;
                }

                int puffCount = Math.Clamp((int)MathF.Ceiling(res.ClearedMass * 0.40f), 1, Math.Min(4, dustSpawnBudget));
                for (int k = 0; k < puffCount && dustSpawnBudget > 0; k++)
                {
                    float frac = (float)_rng.NextDouble();
                    float sx = Math.Clamp(x0 + dx * frac + ((float)_rng.NextDouble() - 0.5f) * 24f, s.Left, s.Right);
                    float sy = MathF.Min(s.Top - 2.0f, res.WeightedY + ((float)_rng.NextDouble() - 0.5f) * 12f);
                    sy = ClampAboveSyntheticFloor(sx, sy);

                    float vx = _cursorVx * 0.28f + ((float)_rng.NextDouble() - 0.5f) * 75f;
                    float vy = _cursorVy * 0.16f - 22f - (float)_rng.NextDouble() * 48f;

                    SpawnDynamicSnowflake(
                        sx,
                        sy,
                        vx,
                        vy,
                        cooldown: 0.25f,
                        mass: 0f,
                        isChunk: false,
                        sizeScale: 0.95f + (float)_rng.NextDouble() * 0.85f,
                        fadeRate: 1.75f + (float)_rng.NextDouble() * 0.85f);
                    dustSpawnBudget--;
                }
            }
        }

        private void ClearLeavesAlongCursorSegment(float x0, float y0, float x1, float y1)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float segLenSq = dx * dx + dy * dy;
            float radius = ClearBrushRadiusPx;
            float radiusSq = radius * radius;
            float minX = MathF.Min(x0, x1) - radius;
            float maxX = MathF.Max(x0, x1) + radius;
            float cursorSpeed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                var leaves = s.Leaves;
                if (leaves == null || leaves.Count == 0)
                    continue;
                if (s.Right < minX || s.Left > maxX)
                    continue;

                bool modified = false;
                for (int j = leaves.Count - 1; j >= 0; j--)
                {
                    var leaf = leaves[j];
                    float wx = s.Left + leaf.RelX;
                    float wy = s.Top - leaf.OffsetY - 2.0f;

                    float t = segLenSq > 0.001f ? Math.Clamp(((wx - x0) * dx + (wy - y0) * dy) / segLenSq, 0f, 1f) : 1f;
                    float cx = x0 + dx * t;
                    float cy = y0 + dy * t;

                    float ddx = wx - cx;
                    float ddy = wy - cy;
                    if (ddx * ddx + ddy * ddy > radiusSq)
                        continue;

                    leaves.RemoveAt(j);
                    modified = true;

                    float launchVx = Math.Clamp(_cursorVx * 0.45f + ddx * 3.5f + ((float)_rng.NextDouble() - 0.5f) * 90f, -320f, 320f);
                    float launchVy = Math.Clamp(_cursorVy * 0.22f - 65f - cursorSpeed * 0.08f - (float)_rng.NextDouble() * 55f, -260f, -24f);
                    SpawnDynamicLeafFromSettled(in leaf, wx, MathF.Min(s.Top - 2.5f, wy), launchVx, launchVy, cooldown: 0.20f, fadeRate: 1.15f);
                }

                if (modified)
                    _persistenceDirty = true;
            }
        }

        private void BrushDriftsAlongCursorSegment(float x0, float y0, float x1, float y1)
        {
            if (_kind is ParticleKind.Leaves or ParticleKind.Sakura)
            {
                BrushLeavesAlongCursorSegment(x0, y0, x1, y1);
                return;
            }

            float segMinX = MathF.Min(x0, x1) - BrushRadiusPx;
            float segMaxX = MathF.Max(x0, x1) + BrushRadiusPx;
            float segMinY = MathF.Min(y0, y1) - BrushRadiusPx;
            float segMaxY = MathF.Max(y0, y1) + BrushRadiusPx;

            float dx = x1 - x0;
            float dy = y1 - y0;
            float segLen = MathF.Sqrt(dx * dx + dy * dy);
            int steps = Math.Clamp((int)MathF.Ceiling(segLen / 8.0f), 1, 10);
            float moveDir = MathF.Abs(_cursorVx) > 16f ? MathF.Sign(_cursorVx) : (MathF.Abs(dx) > 0.8f ? MathF.Sign(dx) : 0f);
            float cursorSpeed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);
            bool sharpFlick = IsSharpCursorFlick(cursorSpeed);
            bool isPressingDown = !sharpFlick && _cursorVy > 22f && MathF.Abs(_cursorVy) > MathF.Abs(_cursorVx) * 0.72f;

            // Cursor requires deliberate motion to push heavy snowbanks:
            // gentle touch lightly brushes the top, firm strokes plow snow forward with tangible weight.
            float speedEffort = Math.Clamp((cursorSpeed - 22f) / 480f, 0.04f, 1.25f);
            float overlapScale = steps <= 1 ? 1.0f : 0.74f;

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                if (s.Heights == null || s.MaxHeight <= 0.20f)
                    continue;

                if (s.Right < segMinX || s.Left > segMaxX)
                    continue;
                if (s.Top + 6f < segMinY || s.Top - s.MaxHeight - 6f > segMaxY)
                    continue;

                float radius = s.IsSynthetic ? 11.0f : BrushRadiusPx;
                float workBudget = (4.6f + segLen * 0.54f) * (0.28f + 1.45f * speedEffort) * (sharpFlick ? 1.65f : 1.0f);
                bool modified = false;
                float ejectedMass = 0f;
                float leftSpillMass = 0f;
                float rightSpillMass = 0f;
                int lastHitCell = Math.Clamp((int)((x1 - s.Left) / CellWidthPx), 0, s.CellCount - 1);
                float lastHitX = x1;
                float lastHitY = s.Top;
                int dustSpawned = 0;

                for (int step = 0; step <= steps && workBudget > 0.04f; step++)
                {
                    float t = steps == 0 ? 1f : (float)step / steps;
                    float px = x0 + dx * t;
                    float py = y0 + dy * t;

                    if (py < s.Top - s.MaxHeight - 7f || py > s.Top + 6f)
                        continue;
                    if (px < s.Left - radius || px > s.Right + radius)
                        continue;

                    int cStart = Math.Clamp((int)MathF.Floor((px - radius - s.Left) / CellWidthPx), 0, s.CellCount - 1);
                    int cEnd = Math.Clamp((int)MathF.Ceiling((px + radius - s.Left) / CellWidthPx), 0, s.CellCount - 1);
                    int frontCell = moveDir != 0f
                        ? (int)MathF.Floor((px + moveDir * (radius * 0.85f + 2.0f) - s.Left) / CellWidthPx)
                        : -1;

                    for (int c = cStart; c <= cEnd && workBudget > 0.04f; c++)
                    {
                        float h = s.Heights[c];
                        if (h <= 0.12f) continue;

                        float cellCenterX = s.Left + (c + 0.5f) * CellWidthPx;
                        float crestY = s.Top - h;
                        if (py < crestY - 5.5f || py > s.Top + 6.5f)
                            continue;

                        float distX = MathF.Abs(cellCenterX - px);
                        float anchorY = Math.Clamp(py, crestY, s.Top);
                        float distY = MathF.Abs(anchorY - py);
                        float distSq = distX * distX + distY * distY;
                        if (distSq > radius * radius) continue;

                        float falloff = 1.0f - MathF.Sqrt(distSq) / radius;
                        float depthInSnow = Math.Clamp((py - (crestY - 5.5f)) / MathF.Max(5.5f, h + 5.5f), 0.28f, 1.0f);

                        // Measure local depth + snow load ahead so big drifts require stronger effort to push
                        float aheadAvg = h;
                        if (moveDir != 0f)
                        {
                            int dir = (int)moveDir;
                            float sum = 0f;
                            int cnt = 0;
                            for (int a = 1; a <= 3; a++)
                            {
                                int ac = c + dir * a;
                                if ((uint)ac < (uint)s.CellCount)
                                {
                                    sum += s.Heights[ac];
                                    cnt++;
                                }
                            }
                            if (cnt > 0) aheadAvg = sum / cnt;
                        }
                        float resistance = 1.0f + h * 0.068f + aheadAvg * 0.058f;

                        float baseFraction = sharpFlick
                            ? (0.48f + 0.34f * MathF.Min(1.0f, speedEffort))
                            : (0.14f + 0.52f * MathF.Min(1.1f, speedEffort));
                        float rawTake = h * baseFraction * falloff * depthInSnow * overlapScale / MathF.Pow(resistance, 0.45f);
                        float maxByBudget = workBudget / MathF.Pow(resistance, 0.65f);
                        float softFloor = sharpFlick ? 0f : MathF.Min(h * 0.12f, 0.55f);
                        float disturbed = Math.Clamp(rawTake, 0f, MathF.Min(maxByBudget, MathF.Max(0f, h - softFloor)));
                        if (disturbed <= 0.03f) continue;

                        workBudget = MathF.Max(0f, workBudget - disturbed * MathF.Pow(resistance, 0.65f));
                        s.Heights[c] = h - disturbed;
                        modified = true;
                        lastHitCell = c;
                        lastHitX = cellCenterX;
                        lastHitY = s.Top - s.Heights[c];

                        float remainingShare = disturbed;

                        if (isPressingDown)
                        {
                            // Vertical press compresses and parts snow gently to both sides; any unplaceable snow stays in place
                            int side = cellCenterX < px ? -1 : 1;
                            int startSideCell = Math.Clamp(c + side * 2, 0, s.CellCount - 1);
                            float unplaced = PushSnowIntoWave(s, startSideCell, side, disturbed * 0.88f, allowEdgeSpill: false);
                            s.Heights[c] += unplaced * 0.72f;
                            remainingShare = disturbed * 0.12f + unplaced * 0.28f;
                        }
                        else if (moveDir != 0f)
                        {
                            // Normal strokes keep snow inside the drift instead of shattering it into airborne particles;
                            // heavy particle scatter only triggers on sharp flicks or very fast strokes.
                            float plowRatio = (sharpFlick || cursorSpeed > 780f) ? 0.42f : 1.0f;
                            float plowAmount = disturbed * plowRatio;
                            remainingShare = disturbed - plowAmount;

                            int pushDir = (int)moveDir;
                            int targetStart = pushDir > 0 ? Math.Max(c + 2, frontCell) : Math.Min(c - 2, frontCell);
                            if ((uint)targetStart >= (uint)s.CellCount)
                            {
                                if (!s.IsSynthetic)
                                {
                                    if (pushDir < 0) leftSpillMass += plowAmount;
                                    else rightSpillMass += plowAmount;
                                }
                                else
                                {
                                    float unbanked = PushSnowIntoWave(s, Math.Clamp(targetStart, 0, s.CellCount - 1), -pushDir, plowAmount, allowEdgeSpill: false);
                                    s.Heights[c] += unbanked;
                                }
                            }
                            else
                            {
                                float overflow = PushSnowIntoWave(s, targetStart, pushDir, plowAmount, allowEdgeSpill: !s.IsSynthetic);
                                if (overflow > 0.01f)
                                {
                                    if (!s.IsSynthetic && ((pushDir < 0 && targetStart <= 5) || (pushDir > 0 && targetStart >= s.CellCount - 6)))
                                    {
                                        if (pushDir < 0) leftSpillMass += overflow;
                                        else rightSpillMass += overflow;
                                    }
                                    else
                                    {
                                        float keepRatio = sharpFlick ? 0.30f : 1.0f;
                                        s.Heights[c] += overflow * keepRatio;
                                        remainingShare += overflow * (1f - keepRatio);
                                    }
                                }
                            }

                            // Subtle massless snow puff on moderate/fast strokes so brushing feels crisp without losing drift snow
                            if (plowRatio >= 0.99f && cursorSpeed > 180f && dustSpawned < 2 && _rng.NextDouble() < 0.25)
                            {
                                SpawnDynamicSnowflake(
                                    lastHitX,
                                    MathF.Min(s.Top - 3.5f, lastHitY - 2.0f),
                                    Math.Clamp(_cursorVx * 0.22f + ((float)_rng.NextDouble() - 0.5f) * 32f, -150f, 150f),
                                    -18f - (float)_rng.NextDouble() * 18f,
                                    cooldown: 0.05f,
                                    mass: 0f,
                                    isChunk: false,
                                    sizeScale: 0.42f);
                                dustSpawned++;
                            }
                        }

                        // Light powder dusting on cursor edge without draining drifts
                        if (!sharpFlick && remainingShare > 0.02f)
                        {
                            float scoopRequest = remainingShare * 0.12f;
                            float scooped = TryCoatCursorFromDrift(scoopRequest, moveDir);
                            remainingShare -= scooped;
                        }

                        ejectedMass += remainingShare;
                        float spawnUnitThreshold = sharpFlick ? 1.85f : 3.2f;
                        while (ejectedMass >= spawnUnitThreshold)
                        {
                            float unit = MathF.Min(ejectedMass, 1.55f + (float)_rng.NextDouble() * 1.35f);
                            float launchVx = Math.Clamp(_cursorVx * 0.26f + ((float)_rng.NextDouble() - 0.5f) * 34f, -210f, 210f);
                            float launchVy = Math.Clamp(-MathF.Abs(_cursorVy) * 0.14f - 28f - cursorSpeed * 0.028f - (float)_rng.NextDouble() * 16f, -165f, -26f);
                            if (!SpawnDynamicSnowflake(
                                lastHitX,
                                MathF.Min(s.Top - 3.5f, lastHitY - 2.0f),
                                launchVx,
                                launchVy,
                                cooldown: 0.035f,
                                mass: unit / BaseSnowDeposit,
                                isChunk: true,
                                sizeScale: -1f))
                            {
                                break;
                            }
                            ejectedMass -= unit;

                            if (dustSpawned < 2 && _rng.NextDouble() < 0.35)
                            {
                                SpawnDynamicSnowflake(
                                    lastHitX,
                                    MathF.Min(s.Top - 3.5f, lastHitY - 2.0f),
                                    launchVx * 0.60f + ((float)_rng.NextDouble() - 0.5f) * 30f,
                                    MathF.Min(-18f, launchVy - 8f),
                                    cooldown: 0.035f,
                                    mass: 0f,
                                    isChunk: false,
                                    sizeScale: 0.42f);
                                dustSpawned++;
                            }
                        }
                    }
                }

                if (modified)
                {
                    if (leftSpillMass >= 0.02f)
                        EmitEdgeSpillParticles(s, -1, leftSpillMass);
                    if (rightSpillMass >= 0.02f)
                        EmitEdgeSpillParticles(s, 1, rightSpillMass);

                    if (ejectedMass >= 0.60f && (sharpFlick || cursorSpeed > 780f))
                    {
                        float launchVx = Math.Clamp(_cursorVx * 0.24f + ((float)_rng.NextDouble() - 0.5f) * 30f, -190f, 190f);
                        float launchVy = Math.Clamp(-MathF.Abs(_cursorVy) * 0.12f - 26f - cursorSpeed * 0.025f, -155f, -24f);
                        if (SpawnDynamicSnowflake(
                            lastHitX,
                            MathF.Min(s.Top - 3.5f, lastHitY - 2.0f),
                            launchVx,
                            launchVy,
                            cooldown: 0.035f,
                            mass: Math.Clamp(ejectedMass / BaseSnowDeposit, 0.25f, 1.35f),
                            isChunk: true,
                            sizeScale: -1f))
                        {
                            ejectedMass = 0f;
                        }
                    }
                    if (ejectedMass > 0.01f)
                    {
                        // Conserve mass: return any unspawned snow back onto the drift
                        DepositGaussian(s, lastHitCell, ejectedMass);
                    }

                    s.NeedsRelaxation = true;
                    RecomputeMaxHeight(s);
                    _persistenceDirty = true;
                }
            }
        }

        private void BrushLeavesAlongCursorSegment(float x0, float y0, float x1, float y1)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float cursorSpeed = MathF.Sqrt(_cursorVx * _cursorVx + _cursorVy * _cursorVy);
            bool liftSwirl = cursorSpeed >= 220f || _cursorAccel > 1700f;
            float radius = liftSwirl ? 16.0f : 13.0f;
            float radiusSq = radius * radius;

            float segMinX = MathF.Min(x0, x1) - radius;
            float segMaxX = MathF.Max(x0, x1) + radius;
            float segMinY = MathF.Min(y0, y1) - radius;
            float segMaxY = MathF.Max(y0, y1) + radius;
            float moveSign = MathF.Abs(_cursorVx) > 20f ? MathF.Sign(_cursorVx) : (MathF.Abs(dx) > 0.4f ? MathF.Sign(dx) : 0f);

            for (int i = 0; i < _visibleSurfaces.Count; i++)
            {
                var s = _visibleSurfaces[i];
                var leaves = s.Leaves;
                if (leaves == null || leaves.Count == 0)
                    continue;

                if (s.Right < segMinX || s.Left > segMaxX)
                    continue;
                float maxLeafH = 0f;
                for (int k = 0; k < leaves.Count; k++)
                {
                    if (leaves[k].OffsetY > maxLeafH) maxLeafH = leaves[k].OffsetY;
                }
                if (s.Top + 8f < segMinY || s.Top - maxLeafH - 12f > segMaxY)
                    continue;

                float cornerPadL = MathF.Max(3.0f, s.CornerRadiusLeft * 0.35f);
                float cornerPadR = MathF.Max(3.0f, s.CornerRadiusRight * 0.35f);
                float maxRelX = MathF.Max(cornerPadL, s.Width - cornerPadR);
                bool modified = false;

                for (int j = leaves.Count - 1; j >= 0; j--)
                {
                    var leaf = leaves[j];
                    float wx = s.Left + leaf.RelX;
                    float wy = s.Top - leaf.OffsetY - 2.0f;

                    // Closest point on cursor segment to leaf center
                    float segLenSq = dx * dx + dy * dy;
                    float t = segLenSq > 0.001f ? Math.Clamp(((wx - x0) * dx + (wy - y0) * dy) / segLenSq, 0f, 1f) : 1f;
                    float cx = x0 + dx * t;
                    float cy = y0 + dy * t;

                    float ddx = wx - cx;
                    float ddy = wy - cy;
                    float distSq = ddx * ddx + ddy * ddy;
                    if (distSq > radiusSq)
                        continue;

                    float falloff = 1.0f - MathF.Sqrt(distSq) / radius;

                    if (liftSwirl)
                    {
                        leaves.RemoveAt(j);
                        modified = true;

                        float sideSplash = MathF.Abs(ddx) > 0.5f ? MathF.Sign(ddx) * 32f : ((float)_rng.NextDouble() - 0.5f) * 64f;
                        float launchVx = Math.Clamp(_cursorVx * 0.44f + (ddx * 3.4f) + sideSplash + ((float)_rng.NextDouble() - 0.5f) * 85f, -260f, 260f);
                        float launchVy = Math.Clamp(_cursorVy * 0.18f - 68f - cursorSpeed * 0.09f - (float)_rng.NextDouble() * 54f, -240f, -28f);
                        SpawnDynamicLeafFromSettled(in leaf, wx, MathF.Min(s.Top - 2.5f, wy), launchVx, launchVy, cooldown: 0.045f);
                    }
                    else
                    {
                        // Gentle touch: glide, tilt, and give a soft upward hop + neighbor ripple
                        float pushX = (MathF.Abs(dx) > 0.1f ? dx * 0.65f : moveSign * 1.4f) * falloff;
                        if (MathF.Abs(pushX) < 0.05f && MathF.Abs(ddx) > 0.2f)
                            pushX = MathF.Sign(ddx) * 0.6f * falloff;

                        leaf.RelX += pushX;
                        leaf.Vx = Math.Clamp(leaf.Vx + pushX * 26f, -135f, 135f);
                        leaf.Vy = Math.Max(leaf.Vy, (14f + (float)_rng.NextDouble() * 16f) * falloff);
                        leaf.Rotation = Math.Clamp(leaf.Rotation + (pushX >= 0f ? 1f : -1f) * falloff * 0.15f, -MathF.PI, MathF.PI);
                        leaf.AngularVel = Math.Clamp(leaf.AngularVel + (pushX >= 0f ? 1f : -1f) * falloff * 2.2f, -5.0f, 5.0f);
                        leaf.IsSettling = true;

                        // Ripple softly to adjacent leaves in stack
                        for (int nIdx = 0; nIdx < leaves.Count; nIdx++)
                        {
                            if (nIdx == j) continue;
                            var nb = leaves[nIdx];
                            float relDist = nb.RelX - leaf.RelX;
                            if (MathF.Abs(relDist) < 14f)
                            {
                                nb.Vx = Math.Clamp(nb.Vx + pushX * 8f + MathF.Sign(relDist) * 12f, -95f, 95f);
                                nb.Vy = Math.Max(nb.Vy, 8f * falloff);
                                nb.AngularVel = Math.Clamp(nb.AngularVel + (pushX >= 0f ? 1f : -1f) * 1.1f, -4.0f, 4.0f);
                                nb.IsSettling = true;
                                leaves[nIdx] = nb;
                            }
                        }

                        // If nudged off card edge, it slips off and flutters down
                        if (!s.IsSynthetic && (leaf.RelX < cornerPadL - 2.0f || leaf.RelX > maxRelX + 2.0f))
                        {
                            leaves.RemoveAt(j);
                            modified = true;
                            float edgeVx = Math.Clamp((leaf.RelX < cornerPadL ? -42f : 42f) + _cursorVx * 0.25f, -160f, 160f);
                            SpawnDynamicLeafFromSettled(in leaf, wx, MathF.Min(s.Top - 2.5f, wy), edgeVx, -16f, cooldown: 0.045f);
                        }
                        else
                        {
                            leaf.RelX = Math.Clamp(leaf.RelX, cornerPadL, maxRelX);
                            leaves[j] = leaf;
                            modified = true;
                        }
                    }
                }

                if (modified)
                    _persistenceDirty = true;
            }
        }

        private void UpdateCursorKinematics(float dt)
        {
            _prevCursorVx = _cursorVx;
            _prevCursorVy = _cursorVy;

            if (_bridge.TryReadPointer(ref _lastCursorVersion, out float nx, out float ny, out bool active, out bool rightButtonDown, out bool resetVelocity))
            {
                _isRmbClearing = active && rightButtonDown && !_isModalOccluded;
                if (!active)
                {
                    _cursorActive = false;
                    _hasPrevCursor = false;
                    _cursorVx = 0f;
                    _cursorVy = 0f;
                    _prevCursorVx = 0f;
                    _prevCursorVy = 0f;
                    _cursorAccel = 0f;
                    _cursorShakeEnergy = 0f;
                    _suppressCursorStepThisFrame = true;
                }
                else
                {
                    float jumpDistSq = (_cursorActive && _hasPrevCursor)
                        ? ((nx - _cursorX) * (nx - _cursorX) + (ny - _cursorY) * (ny - _cursorY))
                        : 0f;

                    if (resetVelocity || !_cursorActive || !_hasPrevCursor || jumpDistSq > (180f * 180f))
                    {
                        _prevCursorX = nx;
                        _prevCursorY = ny;
                        _cursorVx = 0f;
                        _cursorVy = 0f;
                        _prevCursorVx = 0f;
                        _prevCursorVy = 0f;
                        _cursorAccel = 0f;
                        _cursorShakeEnergy = 0f;
                        _hasPrevCursor = true;
                        _suppressCursorStepThisFrame = true;
                    }
                    else
                    {
                        _prevCursorX = _cursorX;
                        _prevCursorY = _cursorY;
                        float instVx = (nx - _cursorX) / dt;
                        float instVy = (ny - _cursorY) / dt;
                        float newVx = _cursorVx * 0.56f + Math.Clamp(instVx, -1350f, 1350f) * 0.44f;
                        float newVy = _cursorVy * 0.56f + Math.Clamp(instVy, -1350f, 1350f) * 0.44f;
                        float instAx = (newVx - _cursorVx) / MathF.Max(dt, 0.004f);
                        float instAy = (newVy - _cursorVy) / MathF.Max(dt, 0.004f);
                        float instAccel = MathF.Sqrt(instAx * instAx + instAy * instAy);
                        _cursorAccel = _cursorAccel * 0.72f + Math.Clamp(instAccel, 0f, 14000f) * 0.28f;

                        // Detect deliberate vigorous back-and-forth shake (direction reversal at speed)
                        float prevSpdSq = _cursorVx * _cursorVx + _cursorVy * _cursorVy;
                        float curSpdSq = newVx * newVx + newVy * newVy;
                        float dot = _cursorVx * newVx + _cursorVy * newVy;
                        if (prevSpdSq > 360f * 360f && curSpdSq > 360f * 360f && dot < -0.20f * MathF.Sqrt(prevSpdSq * curSpdSq))
                        {
                            _cursorShakeEnergy = MathF.Min(2.2f, _cursorShakeEnergy + 0.65f);
                        }
                        else
                        {
                            _cursorShakeEnergy *= MathF.Exp(-4.5f * dt);
                        }

                        _cursorVx = newVx;
                        _cursorVy = newVy;
                    }

                    _cursorX = nx;
                    _cursorY = ny;
                    _cursorActive = true;
                }
            }
            else if (_cursorActive)
            {
                _prevCursorX = _cursorX;
                _prevCursorY = _cursorY;
                float decay = MathF.Exp(-14.0f * dt);
                _cursorVx *= decay;
                _cursorVy *= decay;
                _cursorAccel *= decay;
                _cursorShakeEnergy *= MathF.Exp(-4.5f * dt);
            }
        }
    }
}
