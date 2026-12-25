using System;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private static float GetEffectiveSlopeLimit(float hA, float hB) =>
            MaxSlopePerCell + MathF.Min(0.85f, MathF.Max(hA, hB) * 0.042f);

        internal static bool DepositGaussian(DriftSurface s, int centerCell, float totalVolume)
        {
            EnsureHeightsAllocated(s);
            var h = s.Heights!;
            int n = s.CellCount;
            if (n <= 0 || totalVolume <= 0.001f)
                return false;

            var caps = EnsureHeightCapsAllocated(s);
            bool depositedAny = false;
            float excess = 0f;
            int minTouched = Math.Clamp(centerCell - 2, 0, n - 1);
            int maxTouched = Math.Clamp(centerCell + 2, 0, n - 1);

            for (int k = 0; k < DepositKernel.Length; k++)
            {
                int idx = centerCell + (k - 2);
                if ((uint)idx >= (uint)n)
                {
                    if (!s.IsSynthetic)
                        continue;
                    idx = Math.Clamp(idx, 0, n - 1);
                }

                if (idx < minTouched) minTouched = idx;
                if (idx > maxTouched) maxTouched = idx;

                float share = totalVolume * DepositKernel[k];
                if (share <= 0.001f)
                    continue;

                float cap = caps[idx];
                float headroom = cap - h[idx];
                if (headroom <= 0.0005f)
                {
                    excess += share;
                    continue;
                }

                float softBand = MathF.Max(3.5f, cap * 0.42f);
                float ratio = Math.Clamp(headroom / softBand, 0.0f, 1.0f);
                float gain = ratio * ratio * (3.0f - 2.0f * ratio);
                float add = MathF.Min(share * gain, headroom);

                if (add > 0.0002f)
                {
                    h[idx] += add;
                    depositedAny = true;
                }

                excess += share - add;
            }

            if (excess > 0.002f)
            {
                const int RedistributeRadius = 12;
                int lo = Math.Max(0, centerCell - RedistributeRadius);
                int hi = Math.Min(n - 1, centerCell + RedistributeRadius);

                float totalWeight = 0f;
                for (int i = lo; i <= hi; i++)
                {
                    float headroom = caps[i] - h[i];
                    if (headroom <= 0.015f)
                        continue;

                    int dist = Math.Abs(i - centerCell);
                    totalWeight += headroom / (1.0f + dist * 0.35f);
                }

                if (totalWeight > 0.0001f)
                {
                    for (int i = lo; i <= hi; i++)
                    {
                        float headroom = caps[i] - h[i];
                        if (headroom <= 0.015f)
                            continue;

                        int dist = Math.Abs(i - centerCell);
                        float weight = headroom / (1.0f + dist * 0.35f);
                        float share = excess * (weight / totalWeight);
                        float softBand = MathF.Max(3.5f, caps[i] * 0.42f);
                        float ratio = Math.Clamp(headroom / softBand, 0.0f, 1.0f);
                        float gain = 0.25f + 0.75f * (ratio * ratio * (3.0f - 2.0f * ratio));
                        float add = MathF.Min(share * gain, headroom);

                        if (add > 0.0002f)
                        {
                            h[i] += add;
                            depositedAny = true;
                            if (i < minTouched) minTouched = i;
                            if (i > maxTouched) maxTouched = i;
                        }
                    }
                }
            }

            if (depositedAny)
            {
                RelaxLocalRange(s, minTouched - 3, maxTouched + 3);
            }

            return depositedAny;
        }

        internal readonly struct ClearSegmentResult
        {
            public readonly bool Modified;
            public readonly float ClearedMass;
            public readonly float WeightedX;
            public readonly float WeightedY;
            public readonly int MinTouchedCell;
            public readonly int MaxTouchedCell;

            public ClearSegmentResult(bool modified, float clearedMass, float weightedX, float weightedY, int minTouchedCell, int maxTouchedCell)
            {
                Modified = modified;
                ClearedMass = clearedMass;
                WeightedX = weightedX;
                WeightedY = weightedY;
                MinTouchedCell = minTouchedCell;
                MaxTouchedCell = maxTouchedCell;
            }
        }

        internal static ClearSegmentResult ClearSnowSegment(
            DriftSurface s,
            float x0,
            float y0,
            float x1,
            float y1,
            float dt,
            float radius = ClearBrushRadiusPx)
        {
            var hArr = s.Heights;
            if (hArr == null || s.CellCount <= 0 || s.MaxHeight <= 0.12f)
                return default;

            float minX = MathF.Min(x0, x1) - radius;
            float maxX = MathF.Max(x0, x1) + radius;
            float minY = MathF.Min(y0, y1) - radius;
            float maxY = MathF.Max(y0, y1) + radius;

            if (s.Right < minX || s.Left > maxX)
                return default;
            if (s.Top + 8f < minY || s.Top - s.MaxHeight - 8f > maxY)
                return default;

            float dx = x1 - x0;
            float dy = y1 - y0;
            float segLen = MathF.Sqrt(dx * dx + dy * dy);
            int steps = Math.Clamp((int)MathF.Ceiling(segLen / CellWidthPx), 1, 36);
            float stepStrength = steps <= 1
                ? Math.Clamp(0.42f + dt * 14.0f, 0.42f, 0.88f)
                : 0.78f;

            float rSq = radius * radius;
            float invRSq = 1.0f / MathF.Max(1.0f, rSq);
            bool modified = false;
            float clearedMass = 0f;
            float sumWx = 0f;
            float sumWy = 0f;
            int minTouched = int.MaxValue;
            int maxTouched = int.MinValue;

            for (int step = 0; step <= steps; step++)
            {
                float t = steps == 0 ? 1.0f : (float)step / steps;
                float px = x0 + dx * t;
                float py = y0 + dy * t;

                if (py < s.Top - s.MaxHeight - radius || py > s.Top + radius)
                    continue;
                if (px < s.Left - radius || px > s.Right + radius)
                    continue;

                int cStart = Math.Clamp((int)MathF.Floor((px - radius - s.Left) / CellWidthPx), 0, s.CellCount - 1);
                int cEnd = Math.Clamp((int)MathF.Ceiling((px + radius - s.Left) / CellWidthPx), 0, s.CellCount - 1);

                for (int c = cStart; c <= cEnd; c++)
                {
                    float h = hArr[c];
                    if (h <= 0.08f) continue;

                    float cellCenterX = s.Left + (c + 0.5f) * CellWidthPx;
                    float crestY = s.Top - h;
                    float closestY = Math.Clamp(py, crestY, s.Top);
                    float distX = cellCenterX - px;
                    float distY = closestY - py;
                    float distSq = distX * distX + distY * distY;
                    if (distSq >= rSq) continue;

                    float u2 = distSq * invRSq;
                    float falloff = 1.0f - u2;
                    falloff *= falloff;
                    if (falloff <= 0.01f) continue;

                    float desiredH = py >= s.Top - radius * 0.65f
                        ? 0f
                        : MathF.Max(0f, s.Top - (py + radius * 0.45f * falloff));

                    float maxRemovable = MathF.Max(0f, h - desiredH);
                    if (maxRemovable <= 0.02f) continue;

                    float take = maxRemovable * Math.Clamp(stepStrength * falloff, 0f, 1f);
                    float remaining = h - take;
                    if (desiredH <= 0.05f && remaining < 0.14f && falloff > 0.35f)
                    {
                        take = h;
                        remaining = 0f;
                    }
                    if (take <= 0.02f) continue;

                    hArr[c] = remaining;
                    modified = true;
                    clearedMass += take;
                    sumWx += cellCenterX * take;
                    sumWy += MathF.Min(s.Top - 1.5f, crestY + take * 0.5f) * take;
                    if (c < minTouched) minTouched = c;
                    if (c > maxTouched) maxTouched = c;
                }
            }

            if (!modified)
                return default;

            int midCell = (minTouched + maxTouched) / 2;
            RelaxLocalRange(s, minTouched - 4, maxTouched + 4);
            RecomputeMaxHeight(s);
            if (s.MaxHeight < 0.12f)
            {
                Array.Clear(hArr);
                s.MaxHeight = 0f;
                s.NeedsRelaxation = false;
            }
            else
            {
                s.NeedsRelaxation = true;
            }

            float wx = clearedMass > 0.001f ? sumWx / clearedMass : x1;
            float wy = clearedMass > 0.001f ? sumWy / clearedMass : y1;
            return new ClearSegmentResult(true, clearedMass, wx, wy, minTouched, Math.Max(midCell, maxTouched));
        }

        private static float PushSnowIntoWave(DriftSurface s, int startCell, int dir, float amount, bool allowEdgeSpill)
        {
            if (amount <= 0.001f || s.Heights == null || s.CellCount <= 0)
                return amount;

            var h = s.Heights;
            var caps = EnsureHeightCapsAllocated(s);
            int n = s.CellCount;
            float remaining = amount;

            // Deposit sequentially ahead of the cursor face, piling up a dense front ridge first
            for (int step = 0; step < 10 && remaining > 0.005f; step++)
            {
                int idx = startCell + dir * step;
                if ((uint)idx >= (uint)n)
                {
                    // Synthetic bottom floor retains snow against window edges as a corner bank
                    if (!allowEdgeSpill)
                    {
                        int edgeIdx = Math.Clamp(idx, 0, n - 1);
                        float edgeCap = caps[edgeIdx] * 1.25f;
                        float edgeAdd = MathF.Min(remaining, MathF.Max(0f, edgeCap - h[edgeIdx]));
                        h[edgeIdx] += edgeAdd;
                        remaining -= edgeAdd;
                    }
                    break;
                }

                float share = step < 3 ? 0.56f : 0.78f;
                float take = remaining * share;
                float waveCap = caps[idx] * 1.25f;
                float add = MathF.Min(take, MathF.Max(0f, waveCap - h[idx]));
                h[idx] += add;
                remaining -= add;
            }

            return remaining;
        }

        private void EmitEdgeSpillParticles(DriftSurface s, int edgeSign, float mass)
        {
            float edgeX = edgeSign < 0 ? s.Left - 3.5f : s.Right + 3.5f;
            float edgeY = s.Top - 1.5f;
            float safeY = ClampAboveSyntheticFloor(edgeX, edgeY);
            float leftover = mass;
            int spawned = 0;

            while (leftover >= 0.35f && spawned < 5)
            {
                float unit = MathF.Min(leftover, 1.65f + (float)_rng.NextDouble() * 1.15f);
                float vx = edgeSign * (14f + (float)_rng.NextDouble() * 30f) + _cursorVx * 0.12f;
                float vy = 14f + (float)_rng.NextDouble() * 30f;
                if (!SpawnDynamicSnowflake(
                    edgeX + ((float)_rng.NextDouble() - 0.5f) * 3f,
                    safeY,
                    vx,
                    vy,
                    cooldown: 0.08f,
                    mass: Math.Clamp(unit / BaseSnowDeposit, 0.25f, 1.20f),
                    isChunk: unit >= 0.70f,
                    sizeScale: unit < 0.70f ? 0.52f : -1f))
                {
                    break;
                }
                leftover -= unit;
                spawned++;
            }

            if (leftover > 0.01f && s.Heights != null && s.CellCount > 0)
            {
                int edgeIdx = edgeSign < 0 ? 0 : s.CellCount - 1;
                s.Heights[edgeIdx] += leftover;
            }
        }

        private void SpawnDynamicLeafFromSettled(in SettledLeaf leaf, float x, float y, float vx, float vy, float cooldown, float fadeRate = 0f)
        {
            if (_width <= 0 || _height <= 0) return;
            if (x < -30f || x > _width + 30f || y < -30f || y > _height + 30f) return;

            int slot = _nextDynamicSlot;
            _nextDynamicSlot++;
            if (_nextDynamicSlot >= TotalParticleSlots)
                _nextDynamicSlot = MaxParticles;

            ref var p = ref _items[slot];
            p.X = x;
            p.Y = y;
            p.PrevY = y;
            p.Vx = Math.Clamp(vx, -480f, 480f);
            p.Vy = Math.Clamp(vy, -420f, 420f);
            p.SpeedScale = 0.78f + (float)_rng.NextDouble() * 0.45f;
            p.Mass = 1.0f;
            p.IsChunk = false;
            p.SizeScale = leaf.Scale;
            p.SpinRate = (float)((_rng.NextDouble() - 0.5) * 6.5);
            p.AlphaScale = Math.Clamp(leaf.Alpha / 255f, 0.15f, 1.0f);
            p.FadeRate = fadeRate;
            p.Phase = (float)(_rng.NextDouble() * Math.PI * 2.0);
            p.SwayFreq = 1.1f + (float)_rng.NextDouble() * 1.4f;
            p.SwayAmp = 10.0f + (float)_rng.NextDouble() * 16.0f;
            p.Angle = leaf.Rotation;
            p.Cooldown = cooldown;
            p.PaletteIndex = leaf.PaletteIndex;
            p.SpriteIndex = leaf.SpriteIndex;
            p.IsDynamic = true;
            p.IsActive = true;
        }

        private void ShedSnowFromSurface(DriftSurface s, float fraction, float extraVx, float extraVy)
        {
            if (s.Leaves is { Count: > 0 } && _kind is ParticleKind.Leaves or ParticleKind.Sakura)
            {
                bool fullLeafClear = fraction >= 0.99f;
                int shedCount = 0;
                for (int j = s.Leaves.Count - 1; j >= 0; j--)
                {
                    if (!fullLeafClear && _rng.NextDouble() > fraction) continue;
                    var leaf = s.Leaves[j];
                    s.Leaves.RemoveAt(j);
                    if (shedCount < 28)
                    {
                        SpawnDynamicLeafFromSettled(
                            in leaf,
                            s.Left + leaf.RelX,
                            s.Top - leaf.OffsetY,
                            extraVx + ((float)_rng.NextDouble() - 0.5f) * 45f,
                            MathF.Max(14f, extraVy) + (float)_rng.NextDouble() * 28f,
                            cooldown: 0.16f);
                        shedCount++;
                    }
                }
                if (fullLeafClear) s.Leaves = null;
                _persistenceDirty = true;
            }

            if (s.Heights == null || s.MaxHeight <= 0.20f)
                return;

            float accum = 0f;
            int spawned = 0;
            int dustSpawned = 0;
            const int maxPerShed = 28;
            bool fullClear = fraction >= 0.99f;

            for (int c = 0; c < s.CellCount; c++)
            {
                float h = s.Heights[c];
                if (h <= 0.12f) continue;

                float take = fullClear ? h : h * fraction;
                s.Heights[c] = fullClear ? 0f : h - take;
                accum += take;

                if (accum >= 1.8f && spawned < maxPerShed)
                {
                    float unit = MathF.Min(accum, 1.85f + (float)_rng.NextDouble() * 1.45f);
                    accum -= unit;
                    float cellX = s.Left + (c + 0.5f) * CellWidthPx;
                    float cellY = s.Top - h * 0.5f;
                    float vx = extraVx + ((float)_rng.NextDouble() - 0.5f) * 36f;
                    float vy = MathF.Max(14f, extraVy) + (float)_rng.NextDouble() * 32f;
                    bool shedAsChunk = _kind == ParticleKind.Snow;
                    SpawnDynamicSnowflake(
                        cellX,
                        cellY,
                        vx,
                        vy,
                        cooldown: 0.16f,
                        mass: Math.Clamp(unit / BaseSnowDeposit, 0.45f, 1.45f),
                        isChunk: shedAsChunk,
                        sizeScale: shedAsChunk ? -1f : (0.75f + (float)_rng.NextDouble() * 0.40f));
                    spawned++;

                    if (shedAsChunk && dustSpawned < 3 && _rng.NextDouble() < 0.30)
                    {
                        SpawnDynamicSnowflake(
                            cellX,
                            cellY,
                            vx * 0.72f + ((float)_rng.NextDouble() - 0.5f) * 55f,
                            vy - 14f,
                            cooldown: 0.18f,
                            mass: 0.18f,
                            isChunk: false,
                            sizeScale: 0.45f);
                        dustSpawned++;
                    }
                }
            }

            if (fullClear)
            {
                s.MaxHeight = 0f;
                s.Heights = null;
                s.NeedsRelaxation = false;
            }
            else
            {
                s.NeedsRelaxation = true;
                RecomputeMaxHeight(s);
            }

            _persistenceDirty = true;
        }

        private bool SpawnDynamicSnowflake(
            float x,
            float y,
            float vx,
            float vy,
            float cooldown,
            float mass = 1.0f,
            bool isChunk = false,
            float sizeScale = -1f,
            float fadeRate = 0f)
        {
            if (_width <= 0 || _height <= 0) return false;
            if (x < -30f || x > _width + 30f || y < -30f || y > _height + 30f) return false;

            bool hasRealMass = mass > 0.01f;
            int slot = -1;
            int fallbackDustSlot = -1;

            // Never overwrite active heavy chunks with newly spawned particles so snow mass is never lost
            for (int n = 0; n < MaxDynamicSnowflakes; n++)
            {
                int candidate = MaxParticles + ((_nextDynamicSlot - MaxParticles + n) % MaxDynamicSnowflakes);
                if (!_items[candidate].IsActive)
                {
                    slot = candidate;
                    break;
                }
                if (hasRealMass && fallbackDustSlot < 0 && (!_items[candidate].IsChunk || _items[candidate].Mass <= 0.01f))
                {
                    fallbackDustSlot = candidate;
                }
            }

            if (slot < 0)
            {
                if (!hasRealMass || fallbackDustSlot < 0)
                    return false;
                slot = fallbackDustSlot;
            }

            _nextDynamicSlot = slot + 1;
            if (_nextDynamicSlot >= TotalParticleSlots)
                _nextDynamicSlot = MaxParticles;

            ref var p = ref _items[slot];
            p.X = x;
            p.Y = y;
            p.PrevY = y;
            p.Vx = Math.Clamp(vx, -480f, 480f);
            p.Vy = Math.Clamp(vy, -420f, 420f);
            p.SpeedScale = 0.80f + (float)_rng.NextDouble() * 0.50f;
            float clampedMass = mass <= 0.01f ? 0f : Math.Clamp(mass, 0.18f, 1.85f);
            p.Mass = clampedMass;
            p.IsChunk = isChunk;
            if (isChunk)
            {
                p.SizeScale = sizeScale > 0f
                    ? sizeScale
                    : Math.Clamp(0.68f + (clampedMass - 0.40f) * 0.52f + (float)_rng.NextDouble() * 0.30f, 0.60f, 1.55f);
                p.SpinRate = (float)((_rng.NextDouble() - 0.5) * 9.5);
                p.AlphaScale = 0.92f + (float)_rng.NextDouble() * 0.08f;
            }
            else
            {
                p.SizeScale = sizeScale > 0f ? sizeScale : 0.42f + (float)_rng.NextDouble() * 0.30f;
                p.SpinRate = (float)((_rng.NextDouble() - 0.5) * 6.5);
                p.AlphaScale = 0.72f + (float)_rng.NextDouble() * 0.24f;
            }
            p.FadeRate = fadeRate;
            p.Phase = (float)(_rng.NextDouble() * Math.PI * 2.0);
            p.SwayFreq = 1.1f + (float)_rng.NextDouble() * 1.4f;
            p.SwayAmp = 8.0f + (float)_rng.NextDouble() * 14.0f;
            p.Angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
            p.Cooldown = cooldown;
            p.PaletteIndex = (byte)_rng.Next(0, SnowColors.Length);
            p.SpriteIndex = (byte)_rng.Next(0, 12);
            p.IsDynamic = true;
            p.IsActive = true;
            return true;
        }

        internal static void RelaxLocal(DriftSurface s, int centerCell) =>
            RelaxLocalRange(s, centerCell - 6, centerCell + 6);

        private static void RelaxLocalRange(DriftSurface s, int loCell, int hiCell)
        {
            var h = s.Heights;
            if (h == null || s.CellCount < 2) return;
            var caps = EnsureHeightCapsAllocated(s);
            int lo = Math.Max(0, loCell);
            int hi = Math.Min(s.CellCount - 1, hiCell);
            if (lo >= hi) return;

            for (int pass = 0; pass < 2; pass++)
            {
                bool reverse = (pass & 1) == 1;
                int start = reverse ? hi - 1 : lo;
                int end = reverse ? lo - 1 : hi;
                int step = reverse ? -1 : 1;

                for (int i = start; i != end; i += step)
                {
                    float diff = h[i] - h[i + 1];
                    float slopeLimit = GetEffectiveSlopeLimit(h[i], h[i + 1]);
                    if (diff > slopeLimit)
                    {
                        float move = (diff - slopeLimit) * 0.34f;
                        if (h[i] <= caps[i] + 0.05f)
                            move = MathF.Min(move, MathF.Max(0f, caps[i + 1] - h[i + 1]));
                        if (move > 0f)
                        {
                            h[i] -= move;
                            h[i + 1] += move;
                        }
                    }
                    else if (-diff > slopeLimit)
                    {
                        float move = (-diff - slopeLimit) * 0.34f;
                        if (h[i + 1] <= caps[i + 1] + 0.05f)
                            move = MathF.Min(move, MathF.Max(0f, caps[i] - h[i]));
                        if (move > 0f)
                        {
                            h[i + 1] -= move;
                            h[i] += move;
                        }
                    }
                }
            }
            RecomputeMaxHeight(s);
        }

        private void RelaxSurface(DriftSurface s)
        {
            if (!RelaxSurfaceStep(s, _relaxReversePass))
                s.NeedsRelaxation = false;
            _relaxReversePass = !_relaxReversePass;
        }

        internal static bool RelaxSurfaceStep(DriftSurface s, bool reverse)
        {
            var h = s.Heights;
            if (h == null || s.CellCount < 2)
                return false;

            var caps = EnsureHeightCapsAllocated(s);
            bool movedAny = false;
            int start = reverse ? s.CellCount - 2 : 0;
            int end = reverse ? -1 : s.CellCount - 1;
            int step = reverse ? -1 : 1;

            for (int i = start; i != end; i += step)
            {
                float diff = h[i] - h[i + 1];
                float slopeLimit = GetEffectiveSlopeLimit(h[i], h[i + 1]);
                if (diff > slopeLimit)
                {
                    float move = (diff - slopeLimit) * 0.32f;
                    if (h[i] <= caps[i] + 0.05f)
                        move = MathF.Min(move, MathF.Max(0f, caps[i + 1] - h[i + 1]));
                    if (move > 0.02f)
                    {
                        h[i] -= move;
                        h[i + 1] += move;
                        movedAny = true;
                    }
                }
                else if (-diff > slopeLimit)
                {
                    float move = (-diff - slopeLimit) * 0.32f;
                    if (h[i + 1] <= caps[i + 1] + 0.05f)
                        move = MathF.Min(move, MathF.Max(0f, caps[i] - h[i]));
                    if (move > 0.02f)
                    {
                        h[i + 1] -= move;
                        h[i] += move;
                        movedAny = true;
                    }
                }
            }

            // Soften only sharp isolated 1-cell sawtooth needles so natural piles stay fluffy without flowing like water
            for (int i = 1; i < s.CellCount - 1; i++)
            {
                float neighborMax = MathF.Max(h[i - 1], h[i + 1]);
                if (h[i] > neighborMax + 1.15f)
                {
                    float avg = (h[i - 1] + h[i + 1]) * 0.5f;
                    float d = (h[i] - avg) * 0.22f;
                    float toLeft = d * 0.5f;
                    float toRight = d * 0.5f;
                    if (h[i] <= caps[i] + 0.05f)
                    {
                        toLeft = MathF.Min(toLeft, MathF.Max(0f, caps[i - 1] - h[i - 1]));
                        toRight = MathF.Min(toRight, MathF.Max(0f, caps[i + 1] - h[i + 1]));
                    }
                    float transferred = toLeft + toRight;
                    if (transferred > 0.001f)
                    {
                        h[i] -= transferred;
                        h[i - 1] += toLeft;
                        h[i + 1] += toRight;
                        movedAny = true;
                    }
                }
            }

            // Gently settle snowdrifts down to the organic relief when SnowMaxHeight is reduced
            for (int i = 0; i < s.CellCount; i++)
            {
                float excessOverCap = h[i] - caps[i];
                if (excessOverCap > 0.02f)
                {
                    float settle = MathF.Min(excessOverCap, MathF.Max(0.08f, excessOverCap * 0.16f));
                    h[i] -= settle;
                    movedAny = true;
                }
            }

            // Non-synthetic card edges shed excess height naturally instead of forming vertical cliff walls.
            if (!s.IsSynthetic && s.CellCount >= 6)
            {
                for (int edgeDist = 0; edgeDist < 3; edgeDist++)
                {
                    float edgeLimit = MaxSlopePerCell * (edgeDist + 1) * 1.15f;
                    int leftIdx = edgeDist;
                    int rightIdx = s.CellCount - 1 - edgeDist;
                    if (h[leftIdx] > edgeLimit)
                    {
                        float spill = (h[leftIdx] - edgeLimit) * 0.25f;
                        h[leftIdx] -= spill;
                        movedAny = true;
                    }
                    if (h[rightIdx] > edgeLimit)
                    {
                        float spill = (h[rightIdx] - edgeLimit) * 0.25f;
                        h[rightIdx] -= spill;
                        movedAny = true;
                    }
                }
            }

            RecomputeMaxHeight(s);
            return movedAny;
        }
    }
}
