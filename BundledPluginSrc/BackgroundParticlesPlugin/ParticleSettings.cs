using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Plugins.BackgroundParticles;

internal static class PluginLog
{
    private static Action<string>? _info;
    private static Action<string>? _warn;

    public static void Attach(Action<string>? info, Action<string>? warn)
    {
        _info = info;
        _warn = warn;
    }

    public static void Info(string message) => _info?.Invoke(message);
    public static void Warn(string message) => _warn?.Invoke(message);
}

internal static class ParticlePaths
{
    public static string? AppDataDirOverride { get; set; }

    public static string AppDataDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(AppDataDirOverride))
                return AppDataDirOverride;

            var envOverride = Environment.GetEnvironmentVariable("ZENITH_APPDATA_DIR");
            if (!string.IsNullOrWhiteSpace(envOverride))
                return envOverride;

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".zenith");
        }
    }

    public static string SnowAccumulationFilePath => Path.Combine(AppDataDir, "snow_accumulation.json");
    public static string WeatherAccumulationFilePath => Path.Combine(AppDataDir, "weather_accumulation.json");
    public static string LauncherConfigFilePath => Path.Combine(AppDataDir, "launcher_config.json");
}

internal sealed class ParticleSettings
{
    public string ParticleType { get; set; } = "Off";
    public string LeafPalette { get; set; } = "Autumn";
    public string CustomImagePath { get; set; } = string.Empty;
    public int Count { get; set; } = 45;
    public double Speed { get; set; } = 1.0;
    public double Wind { get; set; } = 0.25;
    public double Size { get; set; } = 1.0;
    public double Opacity { get; set; } = 0.65;
    public bool SnowPhysicsEnabled { get; set; }
    public bool WeatherSnowEnabled { get; set; } = true;
    public bool WeatherLeavesEnabled { get; set; } = true;
    public bool WeatherSakuraEnabled { get; set; } = true;
    public bool SnowBottomAccumulationEnabled { get; set; }
    public bool SnowEvenSettlingEnabled { get; set; }
    public bool SnowCursorInteractionEnabled { get; set; } = true;
    public bool SnowCursorWakeEnabled { get; set; } = true;
    public bool SnowHoverPopEnabled { get; set; } = true;
    public bool SnowPersistenceEnabled { get; set; } = true;
    public double SnowAccumulationRate { get; set; } = 1.0;
    public double SnowMaxHeight { get; set; } = 24.0;

    public static ParticleSettings LoadOrMigrate(IPluginHost host, string pluginId)
    {
        var saved = host.LoadPluginConfig(pluginId);
        var settings = new ParticleSettings();
        if (saved.Count > 0)
        {
            settings.ApplyMap(saved);
            return settings;
        }

        // One-time migration from legacy launcher_config.json so existing particle users keep their settings.
        if (TryMigrateFromLauncherConfig(settings))
        {
            settings.Save(host, pluginId);
        }

        return settings;
    }

    public void Save(IPluginHost host, string pluginId)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase)
        {
            ["particleType"] = JsonSerializer.SerializeToElement(ParticleType),
            ["leafPalette"] = JsonSerializer.SerializeToElement(LeafPalette),
            ["customImagePath"] = JsonSerializer.SerializeToElement(CustomImagePath),
            ["count"] = JsonSerializer.SerializeToElement(Count),
            ["speed"] = JsonSerializer.SerializeToElement(Speed),
            ["wind"] = JsonSerializer.SerializeToElement(Wind),
            ["size"] = JsonSerializer.SerializeToElement(Size),
            ["opacity"] = JsonSerializer.SerializeToElement(Opacity),
            ["snowPhysicsEnabled"] = JsonSerializer.SerializeToElement(SnowPhysicsEnabled),
            ["weatherSnowEnabled"] = JsonSerializer.SerializeToElement(WeatherSnowEnabled),
            ["weatherLeavesEnabled"] = JsonSerializer.SerializeToElement(WeatherLeavesEnabled),
            ["weatherSakuraEnabled"] = JsonSerializer.SerializeToElement(WeatherSakuraEnabled),
            ["snowBottomAccumulationEnabled"] = JsonSerializer.SerializeToElement(SnowBottomAccumulationEnabled),
            ["snowEvenSettlingEnabled"] = JsonSerializer.SerializeToElement(SnowEvenSettlingEnabled),
            ["snowCursorInteractionEnabled"] = JsonSerializer.SerializeToElement(SnowCursorInteractionEnabled),
            ["snowCursorWakeEnabled"] = JsonSerializer.SerializeToElement(SnowCursorWakeEnabled),
            ["snowHoverPopEnabled"] = JsonSerializer.SerializeToElement(SnowHoverPopEnabled),
            ["snowPersistenceEnabled"] = JsonSerializer.SerializeToElement(SnowPersistenceEnabled),
            ["snowAccumulationRate"] = JsonSerializer.SerializeToElement(SnowAccumulationRate),
            ["snowMaxHeight"] = JsonSerializer.SerializeToElement(SnowMaxHeight)
        };
        host.SavePluginConfig(pluginId, map);
    }

    private void ApplyMap(Dictionary<string, JsonElement> map)
    {
        ParticleType = GetString(map, "particleType", ParticleType);
        LeafPalette = GetString(map, "leafPalette", LeafPalette);
        CustomImagePath = GetString(map, "customImagePath", CustomImagePath);
        Count = Math.Clamp(GetInt(map, "count", Count), 10, 160);
        Speed = Math.Clamp(GetDouble(map, "speed", Speed), 0.2, 2.5);
        Wind = Math.Clamp(GetDouble(map, "wind", Wind), -1.5, 1.5);
        Size = Math.Clamp(GetDouble(map, "size", Size), 0.4, 2.2);
        Opacity = Math.Clamp(GetDouble(map, "opacity", Opacity), 0.15, 1.0);
        SnowPhysicsEnabled = GetBool(map, "snowPhysicsEnabled", SnowPhysicsEnabled);
        WeatherSnowEnabled = GetBool(map, "weatherSnowEnabled", WeatherSnowEnabled);
        WeatherLeavesEnabled = GetBool(map, "weatherLeavesEnabled", WeatherLeavesEnabled);
        WeatherSakuraEnabled = GetBool(map, "weatherSakuraEnabled", WeatherSakuraEnabled);
        SnowBottomAccumulationEnabled = GetBool(map, "snowBottomAccumulationEnabled", SnowBottomAccumulationEnabled);
        SnowEvenSettlingEnabled = GetBool(map, "snowEvenSettlingEnabled", SnowEvenSettlingEnabled);
        SnowCursorInteractionEnabled = GetBool(map, "snowCursorInteractionEnabled", SnowCursorInteractionEnabled);
        SnowCursorWakeEnabled = GetBool(map, "snowCursorWakeEnabled", SnowCursorWakeEnabled);
        SnowHoverPopEnabled = GetBool(map, "snowHoverPopEnabled", SnowHoverPopEnabled);
        SnowPersistenceEnabled = GetBool(map, "snowPersistenceEnabled", SnowPersistenceEnabled);
        SnowAccumulationRate = Math.Clamp(GetDouble(map, "snowAccumulationRate", SnowAccumulationRate), 0.3, 3.0);
        SnowMaxHeight = Math.Clamp(GetDouble(map, "snowMaxHeight", SnowMaxHeight), 6.0, 48.0);
    }

    private static bool TryMigrateFromLauncherConfig(ParticleSettings target)
    {
        try
        {
            var path = ParticlePaths.LauncherConfigFilePath;
            if (!File.Exists(path)) return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            bool foundAny = false;
            string ReadStr(string prop, string fallback)
            {
                if (TryGetProp(root, prop, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    foundAny = true;
                    return el.GetString() ?? fallback;
                }
                return fallback;
            }
            bool ReadBool(string prop, bool fallback)
            {
                if (TryGetProp(root, prop, out var el) && (el.ValueKind is JsonValueKind.True or JsonValueKind.False))
                {
                    foundAny = true;
                    return el.GetBoolean();
                }
                return fallback;
            }
            int ReadInt(string prop, int fallback)
            {
                if (TryGetProp(root, prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v))
                {
                    foundAny = true;
                    return v;
                }
                return fallback;
            }
            double ReadDouble(string prop, double fallback)
            {
                if (TryGetProp(root, prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v))
                {
                    foundAny = true;
                    return v;
                }
                return fallback;
            }

            target.ParticleType = ReadStr("ParticleType", target.ParticleType);
            target.LeafPalette = ReadStr("ParticleLeafPalette", target.LeafPalette);
            target.CustomImagePath = ReadStr("ParticleCustomImagePath", target.CustomImagePath);
            target.Count = Math.Clamp(ReadInt("ParticleCount", target.Count), 10, 160);
            target.Speed = Math.Clamp(ReadDouble("ParticleSpeed", target.Speed), 0.2, 2.5);
            target.Wind = Math.Clamp(ReadDouble("ParticleWind", target.Wind), -1.5, 1.5);
            target.Size = Math.Clamp(ReadDouble("ParticleSize", target.Size), 0.4, 2.2);
            target.Opacity = Math.Clamp(ReadDouble("ParticleOpacity", target.Opacity), 0.15, 1.0);
            target.SnowPhysicsEnabled = ReadBool("SnowPhysicsEnabled", target.SnowPhysicsEnabled);
            target.WeatherSnowEnabled = ReadBool("WeatherSnowEnabled", target.WeatherSnowEnabled);
            target.WeatherLeavesEnabled = ReadBool("WeatherLeavesEnabled", target.WeatherLeavesEnabled);
            target.WeatherSakuraEnabled = ReadBool("WeatherSakuraEnabled", target.WeatherSakuraEnabled);
            target.SnowBottomAccumulationEnabled = ReadBool("SnowBottomAccumulationEnabled", target.SnowBottomAccumulationEnabled);
            target.SnowEvenSettlingEnabled = ReadBool("SnowEvenSettlingEnabled", target.SnowEvenSettlingEnabled);
            target.SnowCursorInteractionEnabled = ReadBool("SnowCursorInteractionEnabled", target.SnowCursorInteractionEnabled);
            target.SnowCursorWakeEnabled = ReadBool("SnowCursorWakeEnabled", target.SnowCursorWakeEnabled);
            target.SnowHoverPopEnabled = ReadBool("SnowHoverPopEnabled", target.SnowHoverPopEnabled);
            target.SnowPersistenceEnabled = ReadBool("SnowPersistenceEnabled", target.SnowPersistenceEnabled);
            target.SnowAccumulationRate = Math.Clamp(ReadDouble("SnowAccumulationRate", target.SnowAccumulationRate), 0.3, 3.0);
            target.SnowMaxHeight = Math.Clamp(ReadDouble("SnowMaxHeight", target.SnowMaxHeight), 6.0, 48.0);
            return foundAny;
        }
        catch (Exception ex)
        {
            PluginLog.Warn($"Legacy particle migration skipped: {ex.Message}");
            return false;
        }
    }

    private static bool TryGetProp(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string GetString(Dictionary<string, JsonElement> map, string key, string fallback) =>
        map.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? fallback : fallback;

    private static bool GetBool(Dictionary<string, JsonElement> map, string key, bool fallback) =>
        map.TryGetValue(key, out var el) && (el.ValueKind is JsonValueKind.True or JsonValueKind.False) ? el.GetBoolean() : fallback;

    private static int GetInt(Dictionary<string, JsonElement> map, string key, int fallback) =>
        map.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : fallback;

    private static double GetDouble(Dictionary<string, JsonElement> map, string key, double fallback) =>
        map.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) ? v : fallback;
}
