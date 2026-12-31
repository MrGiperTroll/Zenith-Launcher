using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Plugins.BackgroundParticles;

public partial class ParticleOverlayControl
{
    internal sealed partial class ParticleVisualHandler
    {
        private void ApplyLoadedSnowData(WeatherAccumulationData data)
        {
            if (!_snowPersistenceEnabled)
                return;

            bool hasFloatModes = data.FloatModes is { Count: > 0 };
            bool hasHeightModes = data.Modes is { Count: > 0 };
            bool hasLeafModes = data.LeafModes is { Count: > 0 };
            if (!hasFloatModes && !hasHeightModes && !hasLeafModes)
                return;

            int dataVersion = data.Version;
            if (hasFloatModes)
            {
                foreach (var (modeName, pages) in data.FloatModes!)
                {
                    if (pages == null || pages.Count == 0) continue;
                    var modeKind = ParseKind(modeName);
                    if (modeKind != ParticleKind.Snow) continue;
                    var store = GetStoreForKind(modeKind);

                    foreach (var (pageKey, surfaces) in pages)
                    {
                        if (string.IsNullOrWhiteSpace(pageKey) || surfaces == null) continue;
                        foreach (var (surfaceId, floats) in surfaces)
                        {
                            if (string.IsNullOrWhiteSpace(surfaceId) || floats == null || floats.Length == 0)
                                continue;

                            var s = GetOrCreateSurface(store, pageKey, surfaceId, _sessionSnowCapSeed, _snowMaxHeight);
                            if (s.CellCount > 0)
                            {
                                if (s.MaxHeight <= 0.25f)
                                {
                                    UnpackFloatsIntoSurface(s, floats);
                                }
                            }
                            else
                            {
                                s.PendingSavedFloats = floats;
                            }
                        }
                    }
                }
            }

            if (hasHeightModes)
            {
                foreach (var (modeName, pages) in data.Modes!)
                {
                    if (pages == null || pages.Count == 0) continue;
                    var modeKind = ParseKind(modeName);
                    if (modeKind != ParticleKind.Snow) continue;
                    var store = GetStoreForKind(modeKind);

                    foreach (var (pageKey, surfaces) in pages)
                    {
                        if (string.IsNullOrWhiteSpace(pageKey) || surfaces == null) continue;
                        foreach (var (surfaceId, bytes) in surfaces)
                        {
                            if (string.IsNullOrWhiteSpace(surfaceId) || bytes == null || bytes.Length == 0)
                                continue;

                            var s = GetOrCreateSurface(store, pageKey, surfaceId, _sessionSnowCapSeed, _snowMaxHeight);
                            if (s.PendingSavedFloats != null)
                                continue;

                            if (s.CellCount > 0)
                            {
                                if (s.MaxHeight <= 0.25f)
                                {
                                    UnpackBytesIntoSurface(s, bytes, dataVersion);
                                }
                            }
                            else
                            {
                                s.PendingSavedBytes = bytes;
                                s.PendingSavedVersion = dataVersion;
                            }
                        }
                    }
                }
            }

            if (hasLeafModes)
            {
                foreach (var (modeName, pages) in data.LeafModes!)
                {
                    if (pages == null || pages.Count == 0) continue;
                    var modeKind = ParseKind(modeName);
                    if (modeKind != ParticleKind.Leaves && modeKind != ParticleKind.Sakura) continue;
                    var store = GetStoreForKind(modeKind);

                    foreach (var (pageKey, surfaces) in pages)
                    {
                        if (string.IsNullOrWhiteSpace(pageKey) || surfaces == null) continue;
                        foreach (var (surfaceId, savedLeaves) in surfaces)
                        {
                            if (string.IsNullOrWhiteSpace(surfaceId) || savedLeaves == null || savedLeaves.Count == 0)
                                continue;

                            var s = GetOrCreateSurface(store, pageKey, surfaceId, _sessionSnowCapSeed, _snowMaxHeight);
                            if (s.CellCount > 0 && s.Width > 4f)
                            {
                                if (!s.HasLeaves)
                                {
                                    UnpackLeavesIntoSurface(s, savedLeaves, modeKind);
                                }
                            }
                            else
                            {
                                s.PendingSavedLeaves = new List<SettledLeaf>(savedLeaves);
                            }
                        }
                    }
                }
            }

            _persistenceDirty = false;
            _bridge.SetLatestPersistence(data, WeatherAccumulationStore.CurrentGeneration);
            Invalidate();
        }

        private void UnpackLeavesIntoSurface(DriftSurface s, List<SettledLeaf> saved, ParticleKind? mode = null)
        {
            if (saved.Count == 0 || s.Width <= 4f) return;

            float cornerPadL = MathF.Max(3.0f, s.CornerRadiusLeft * 0.35f);
            float cornerPadR = MathF.Max(3.0f, s.CornerRadiusRight * 0.35f);
            float minRelX = cornerPadL;
            float maxRelX = MathF.Max(minRelX, s.Width - cornerPadR);
            var limits = GetLeafPileLimits(s, mode ?? _kind);
            // Read at most the old bounded persisted format's maximum.
            int startIdx = Math.Max(0, saved.Count - 480);
            s.Leaves ??= new List<SettledLeaf>(Math.Min(saved.Count, limits.Capacity));
            s.Leaves.Clear();
            for (int i = startIdx; i < saved.Count; i++)
            {
                var item = saved[i];
                item.RelX = Math.Clamp(item.RelX, minRelX, maxRelX);
                item.OffsetY = MathF.Max(0f, item.OffsetY);
                item.Scale = Math.Clamp(item.Scale, 0.45f, 1.85f);
                if (item.Alpha < 40) item.Alpha = 215;
                item.TargetOffsetY = item.OffsetY;
                item.TargetRotation = item.Rotation;
                item.IsSettling = false;
                s.Leaves.Add(item);
            }
            ReflowLeafPile(s, mode ?? _kind, snap: true);
        }

        internal static void UnpackFloatsIntoSurface(DriftSurface s, float[] floats)
        {
            if (floats.Length == 0 || s.CellCount <= 0) return;
            EnsureHeightsAllocated(s);

            int n = s.CellCount;
            int srcLen = floats.Length;
            float max = 0f;

            for (int i = 0; i < n; i++)
            {
                float srcPos = srcLen > 1 && n > 1
                    ? (float)i / (n - 1) * (srcLen - 1)
                    : 0f;
                int lo = Math.Clamp((int)MathF.Floor(srcPos), 0, srcLen - 1);
                int hi = Math.Clamp(lo + 1, 0, srcLen - 1);
                float t = srcPos - lo;
                float val = MathF.Max(0f, floats[lo] * (1f - t) + floats[hi] * t);
                s.Heights![i] = val;
                if (val > max) max = val;
            }

            s.MaxHeight = max;
            s.NeedsRelaxation = max > 0.25f;
        }

        private void UnpackBytesIntoSurface(DriftSurface s, byte[] bytes, int dataVersion)
        {
            if (bytes.Length == 0 || s.CellCount <= 0) return;
            EnsureHeightsAllocated(s);

            int n = s.CellCount;
            int srcLen = bytes.Length;
            float max = 0f;
            float srcMaxHeight = dataVersion switch
            {
                >= 4 => PersistenceMaxHeightV4Px,
                >= 2 => PersistenceMaxHeightPx,
                _ => LegacyDriftHeightPx
            };
            float scale = srcMaxHeight / 255.0f;

            for (int i = 0; i < n; i++)
            {
                float srcPos = srcLen > 1 && n > 1
                    ? (float)i / (n - 1) * (srcLen - 1)
                    : 0f;
                int lo = Math.Clamp((int)MathF.Floor(srcPos), 0, srcLen - 1);
                int hi = Math.Clamp(lo + 1, 0, srcLen - 1);
                float t = srcPos - lo;
                float val = (bytes[lo] * (1f - t) + bytes[hi] * t) * scale;
                s.Heights![i] = val;
                if (val > max) max = val;
            }

            s.MaxHeight = max;
            s.NeedsRelaxation = max > 0.25f;
        }

        private WeatherAccumulationData BuildPersistenceSnapshot()
        {
            var result = new WeatherAccumulationData { Version = 5 };

            PackFloatStoreIntoMode(result, "Snow", _snowStore);
            PackLeafStoreIntoMode(result, "Leaves", _leavesStore);
            PackLeafStoreIntoMode(result, "Sakura", _sakuraStore);

            return result;
        }

        private static void PackLeafStoreIntoMode(
            WeatherAccumulationData target,
            string modeKey,
            Dictionary<string, Dictionary<string, DriftSurface>> store)
        {
            if (store.Count == 0) return;

            Dictionary<string, Dictionary<string, List<SettledLeaf>>>? modePages = null;
            foreach (var (pageKey, pageDict) in store)
            {
                Dictionary<string, List<SettledLeaf>>? savedPage = null;
                foreach (var (surfaceId, s) in pageDict)
                {
                    List<SettledLeaf>? packed = null;
                    if (s.Leaves is { Count: > 0 })
                    {
                        packed = new List<SettledLeaf>(s.Leaves);
                    }
                    else if (s.PendingSavedLeaves is { Count: > 0 })
                    {
                        packed = new List<SettledLeaf>(s.PendingSavedLeaves);
                    }

                    if (packed != null)
                    {
                        savedPage ??= new Dictionary<string, List<SettledLeaf>>(StringComparer.Ordinal);
                        savedPage[surfaceId] = packed;
                    }
                }

                if (savedPage != null && savedPage.Count > 0)
                {
                    modePages ??= new Dictionary<string, Dictionary<string, List<SettledLeaf>>>(StringComparer.Ordinal);
                    modePages[pageKey] = savedPage;
                }
            }

            if (modePages != null && modePages.Count > 0)
            {
                target.LeafModes[modeKey] = modePages;
            }
        }

        internal static void PackFloatStoreIntoMode(
            WeatherAccumulationData target,
            string modeKey,
            Dictionary<string, Dictionary<string, DriftSurface>> store)
        {
            if (store.Count == 0) return;

            Dictionary<string, Dictionary<string, float[]>>? modePages = null;
            foreach (var (pageKey, pageDict) in store)
            {
                Dictionary<string, float[]>? savedPage = null;
                foreach (var (surfaceId, s) in pageDict)
                {
                    float[]? packed = null;
                    if (s.Heights is { Length: > 0 } heights && s.MaxHeight > 0.25f)
                    {
                        // Persist the actual owned array, never stale shape metadata.
                        packed = new float[heights.Length];
                        bool anyNonZero = false;
                        for (int i = 0; i < heights.Length; i++)
                        {
                            float v = MathF.Round(MathF.Max(0f, heights[i]), 2);
                            packed[i] = v;
                            if (v > 0.05f) anyNonZero = true;
                        }
                        if (!anyNonZero) packed = null;
                    }
                    else if (s.PendingSavedFloats is { Length: > 0 })
                    {
                        packed = s.PendingSavedFloats;
                    }
                    else if (s.PendingSavedBytes is { Length: > 0 } legacyBytes)
                    {
                        float srcMaxHeight = s.PendingSavedVersion switch
                        {
                            >= 4 => PersistenceMaxHeightV4Px,
                            >= 2 => PersistenceMaxHeightPx,
                            _ => LegacyDriftHeightPx
                        };
                        float scale = srcMaxHeight / 255.0f;
                        packed = new float[legacyBytes.Length];
                        for (int i = 0; i < legacyBytes.Length; i++)
                        {
                            packed[i] = MathF.Round(legacyBytes[i] * scale, 2);
                        }
                    }

                    if (packed != null)
                    {
                        savedPage ??= new Dictionary<string, float[]>(StringComparer.Ordinal);
                        savedPage[surfaceId] = packed;
                    }
                }

                if (savedPage != null && savedPage.Count > 0)
                {
                    modePages ??= new Dictionary<string, Dictionary<string, float[]>>(StringComparer.Ordinal);
                    modePages[pageKey] = savedPage;
                }
            }

            if (modePages != null && modePages.Count > 0)
            {
                target.FloatModes[modeKey] = modePages;
            }
        }

        private void TriggerBackgroundPersistenceSave(long nowTicks)
        {
            if (!_snowPersistenceEnabled)
            {
                _persistenceDirty = false;
                return;
            }

            _persistenceDirty = false;
            _lastSaveTicks = nowTicks;
            var saveGeneration = WeatherAccumulationStore.CurrentGeneration;
            var snapshot = BuildPersistenceSnapshot();
            _bridge.SetLatestPersistence(snapshot, saveGeneration);

            if (Interlocked.CompareExchange(ref _pendingSaveInFlight, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    var (latest, latestGen) = _bridge.TakeLatestPersistenceCopyWithGeneration();
                    var dataToSave = latest ?? snapshot;
                    var effectiveGen = latest != null ? latestGen : saveGeneration;
                    WeatherAccumulationStore.SaveIfCurrent(dataToSave, effectiveGen);
                }
                finally
                {
                    Interlocked.Exchange(ref _pendingSaveInFlight, 0);
                }
            });
        }

        private void FlushPersistenceNow(bool syncToDisk)
        {
            if (!_snowPersistenceEnabled || (_snowStore.Count == 0 && _leavesStore.Count == 0 && _sakuraStore.Count == 0))
                return;

            _persistenceDirty = false;
            _lastSaveTicks = Stopwatch.GetTimestamp();
            var saveGeneration = WeatherAccumulationStore.CurrentGeneration;
            var snapshot = BuildPersistenceSnapshot();
            _bridge.SetLatestPersistence(snapshot, saveGeneration);

            if (syncToDisk)
            {
                WeatherAccumulationStore.SaveIfCurrent(snapshot, saveGeneration);
            }
        }

        private void ClearAllDrifts()
        {
            ReleaseRidgeCache();
            WeatherAccumulationStore.AdvanceGeneration();
            ClearStore(_snowStore);
            ClearStore(_leavesStore);
            ClearStore(_sakuraStore);

            _sessionSnowCapSeed = Random.Shared.Next(1, int.MaxValue);

            for (int i = MaxParticles; i < TotalParticleSlots; i++)
            {
                _items[i].IsActive = false;
            }

            _persistenceDirty = false;
            Array.Clear(_cursorPixelSnow);
            _cursorPixelMax = 0f;
            _cursorShakeEnergy = 0f;
            _bridge.ResetLatestPersistence();
            Invalidate();
        }

        private static void ClearStore(Dictionary<string, Dictionary<string, DriftSurface>> store)
        {
            foreach (var pageDict in store.Values)
            {
                foreach (var s in pageDict.Values)
                {
                    s.Heights = null;
                    s.HeightCaps = null;
                    s.HeightCapsSeed = 0;
                    s.HeightCapsMaxHeightPx = 0f;
                    s.CapSeed = 0;
                    s.PendingSavedFloats = null;
                    s.PendingSavedBytes = null;
                    s.Leaves = null;
                    s.PendingSavedLeaves = null;
                    s.MaxHeight = 0f;
                    s.NeedsRelaxation = false;
                }
            }
            store.Clear();
        }

        private void ReleaseActiveVisibleState(bool releaseStores)
        {
            ReleaseDepthOcclusion();
            ReleaseRidgeCache();
            _visibleSurfaces.Clear();
            _prevVisibleSurfaces.Clear();
            _localSnapshotCount = 0;
            _lastSnapshotVersion = -1;
            _cursorActive = false;
            _isRmbClearing = false;
            _hasPrevCursor = false;
            Array.Clear(_cursorPixelSnow);
            _cursorPixelMax = 0f;
            _cursorShakeEnergy = 0f;

            for (int i = MaxParticles; i < TotalParticleSlots; i++)
            {
                _items[i].IsActive = false;
            }

            if (releaseStores)
            {
                _snowStore.Clear();
                _leavesStore.Clear();
                _sakuraStore.Clear();
                _persistenceDirty = false;
            }
        }

        private void ReleaseAllSnowPhysicsMemory()
        {
            ReleaseActiveVisibleState(releaseStores: true);
        }
    }
}
