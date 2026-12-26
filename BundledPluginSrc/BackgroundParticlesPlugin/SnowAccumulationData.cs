using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace ZenithLauncher.Plugins.BackgroundParticles;

/// <summary>
/// Legacy v1/v2 snow-only heightmap schema (kept for transparent migration into weather_accumulation.json).
/// </summary>
public sealed class SnowAccumulationData
{
    public int Version { get; set; } = 1;
    public Dictionary<string, Dictionary<string, byte[]>> Pages { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Compact per-leaf / per-petal accumulation item (~24 bytes) for realistic individual leaf piles.
/// </summary>
public struct SettledLeaf
{
    public float RelX { get; set; }
    public float OffsetY { get; set; }
    public float Rotation { get; set; }
    public float Scale { get; set; }
    public byte SpriteIndex { get; set; }
    public byte PaletteIndex { get; set; }
    public byte Alpha { get; set; }

    [JsonIgnore] public float Vx;
    [JsonIgnore] public float Vy;
    [JsonIgnore] public float AngularVel;
    [JsonIgnore] public float TargetOffsetY;
    [JsonIgnore] public float TargetRotation;
    [JsonIgnore] public bool IsSettling;
}

/// <summary>
/// Persisted weather accumulation: 1D quantized heightmaps for Snow (Modes)
/// and individual SettledLeaf records for Leaves and Sakura (LeafModes).
/// </summary>
public sealed class WeatherAccumulationData
{
    public int Version { get; set; } = 5;
    public Dictionary<string, Dictionary<string, Dictionary<string, byte[]>>> Modes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, Dictionary<string, float[]>>> FloatModes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, Dictionary<string, List<SettledLeaf>>>> LeafModes { get; set; } = new(StringComparer.Ordinal);
}

public static class WeatherAccumulationStore
{
    private static readonly object FileGate = new();
    private static long _generation;

    public static long CurrentGeneration => Interlocked.Read(ref _generation);
    public static long AdvanceGeneration() => Interlocked.Increment(ref _generation);
    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static WeatherAccumulationData Load()
    {
        try
        {
            var path = ParticlePaths.WeatherAccumulationFilePath;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var data = JsonSerializer.Deserialize<WeatherAccumulationData>(json, CompactJsonOptions);
                    if (data != null)
                    {
                        data.Modes ??= new Dictionary<string, Dictionary<string, Dictionary<string, byte[]>>>(StringComparer.Ordinal);
                        data.FloatModes ??= new Dictionary<string, Dictionary<string, Dictionary<string, float[]>>>(StringComparer.Ordinal);
                        data.LeafModes ??= new Dictionary<string, Dictionary<string, Dictionary<string, List<SettledLeaf>>>>(StringComparer.Ordinal);
                        return data;
                    }
                }
            }

            // One-time fallback migration from legacy snow_accumulation.json
            var legacyPath = ParticlePaths.SnowAccumulationFilePath;
            if (File.Exists(legacyPath))
            {
                var legacyJson = File.ReadAllText(legacyPath, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(legacyJson))
                {
                    var legacy = JsonSerializer.Deserialize<SnowAccumulationData>(legacyJson, CompactJsonOptions);
                    if (legacy?.Pages is { Count: > 0 })
                    {
                        var migrated = new WeatherAccumulationData { Version = legacy.Version >= 2 ? 3 : 1 };
                        migrated.Modes["Snow"] = legacy.Pages;
                        return migrated;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            PluginLog.Warn($"Failed to load weather accumulation data: {ex.Message}");
        }
        return new WeatherAccumulationData();
    }

    public static void Save(WeatherAccumulationData data)
    {
        SaveIfCurrent(data, CurrentGeneration);
    }

    public static void SaveIfCurrent(WeatherAccumulationData data, long expectedGeneration)
    {
        if (data == null) return;
        lock (FileGate)
        {
            if (expectedGeneration != Interlocked.Read(ref _generation))
                return;
            try
            {
                Directory.CreateDirectory(ParticlePaths.AppDataDir);
                var path = ParticlePaths.WeatherAccumulationFilePath;
                var tmpPath = path + ".tmp";
                var json = JsonSerializer.Serialize(data, CompactJsonOptions);
                File.WriteAllText(tmpPath, json, Encoding.UTF8);
                File.Move(tmpPath, path, overwrite: true);
            }
            catch (Exception ex)
            {
                PluginLog.Warn($"Failed to save weather accumulation data: {ex.Message}");
            }
        }
    }

    public static void ClearFile()
    {
        lock (FileGate)
        {
            try
            {
                DeleteIfExists(ParticlePaths.WeatherAccumulationFilePath);
                DeleteIfExists(ParticlePaths.WeatherAccumulationFilePath + ".tmp");
                DeleteIfExists(ParticlePaths.SnowAccumulationFilePath);
                DeleteIfExists(ParticlePaths.SnowAccumulationFilePath + ".tmp");
            }
            catch (Exception ex)
            {
                PluginLog.Warn($"Failed to clear weather accumulation file: {ex.Message}");
            }
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
