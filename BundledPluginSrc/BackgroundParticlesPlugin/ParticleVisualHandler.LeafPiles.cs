using System;
using System.Collections.Generic;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        // Collision density follows the actual sprite width; leaves are not a snow heightmap.
        // Limit each little cluster independently, rather than evicting the oldest leaf anywhere.
        internal readonly struct LeafPileLimits(float width, float spriteSize, float maxHeight)
        {
            internal float Radius => Math.Clamp(spriteSize * 0.80f, 6f, 36f);
            private float Pitch => Math.Clamp(spriteSize * 0.22f, 2.35f, 8f);
            internal int Layers => Math.Clamp((int)(maxHeight / MathF.Max(spriteSize * 0.65f, 8f)), 1, 3);
            internal int Capacity => Math.Clamp((int)MathF.Ceiling(width / Radius) * Layers, 1, 480);
            // A single large sprite can exceed a very small drift limit by itself;
            // in that case it may lie flat, but cannot form an additional raised stack.
            internal float MaxOffset(float scale) => MathF.Max(0f, maxHeight - spriteSize * scale * 0.90f);
            internal float StackTop(List<SettledLeaf>? leaves, int count, float x, out int neighbors)
            {
                neighbors = 0;
                float top = 0f;
                if (leaves == null) return top;
                for (int i = 0; i < count; i++)
                {
                    if (MathF.Abs(leaves[i].RelX - x) >= Radius) continue;
                    neighbors++;
                    top = MathF.Max(top, leaves[i].TargetOffsetY + Pitch);
                }
                return top;
            }
            internal bool HasRoom(int count, int neighbors, float top, float scale) =>
                count < Capacity && neighbors < Layers && (neighbors == 0 || top <= MaxOffset(scale));
        }

        private LeafPileLimits GetLeafPileLimits(DriftSurface s, ParticleKind kind) =>
            new(s.Width, (kind == ParticleKind.Sakura ? 11f : 15.5f) * _size, _snowMaxHeight);

        // Used upon restore, resize, changed preferences, or after actual leaf movement settles.
        // No traversal/allocations on ordinary unchanged frames. Retain the oldest supporting
        // leaves, not unsupported upper layers. X stays continuous, not snapped to slots.
        internal static bool NormalizeLeafPile(List<SettledLeaf> leaves, LeafPileLimits limits,
            float minX, float maxX, bool snap, Action<SettledLeaf>? overflow = null)
        {
            bool changed = false;
            int kept = 0;
            for (int i = 0; i < leaves.Count; i++)
            {
                var leaf = leaves[i];
                leaf.RelX = Math.Clamp(leaf.RelX, minX, maxX);
                float top = limits.StackTop(leaves, kept, leaf.RelX, out int neighbors);
                if (!limits.HasRoom(kept, neighbors, top, leaf.Scale))
                {
                    overflow?.Invoke(leaf);
                    changed = true;
                    continue;
                }

                float target = MathF.Min(top, limits.MaxOffset(leaf.Scale));
                if (MathF.Abs(leaf.TargetOffsetY - target) > 0.05f ||
                    leaf.OffsetY > limits.MaxOffset(leaf.Scale))
                {
                    changed = true;
                    leaf.TargetOffsetY = target;
                    leaf.OffsetY = snap ? target : Math.Clamp(leaf.OffsetY, target, limits.MaxOffset(leaf.Scale));
                    leaf.IsSettling = !snap;
                }
                leaves[kept++] = leaf;
            }
            if (kept < leaves.Count) leaves.RemoveRange(kept, leaves.Count - kept);
            return changed;
        }

        private void ReflowLeafPile(DriftSurface s, ParticleKind kind, bool snap, bool shedOverflow = false)
        {
            if (s.Leaves is not { Count: > 0 } leaves) return;
            float minX = MathF.Max(3f, s.CornerRadiusLeft * 0.35f);
            float maxX = MathF.Max(minX, s.Width - MathF.Max(3f, s.CornerRadiusRight * 0.35f));
            Action<SettledLeaf>? overflow = shedOverflow && !s.IsSynthetic
                ? leaf => SpawnDynamicLeafFromSettled(in leaf, s.Left + leaf.RelX,
                    s.Top - leaf.OffsetY - 2f, leaf.Vx, -8f, cooldown: 0.15f)
                : null;
            if (NormalizeLeafPile(leaves, GetLeafPileLimits(s, kind), minX, maxX, snap, overflow))
                _persistenceDirty = true;
            s.LeafLayoutDirty = false;
        }
    }
}
