using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace ZenithLauncher.Services.Servers;

/// <summary>
/// Manages server configuration files (server.properties, run.bat),
/// plugins/mods metadata, player lists (ops, whitelist, banned),
/// world resets, and local network endpoints.
/// </summary>
public static class ServerConfigAndFilesService
{
    public static Dictionary<string, string> LoadProperties(string serverDir)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(serverDir, "server.properties");
        if (!File.Exists(file)) return props;

        foreach (var line in File.ReadAllLines(file))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#") || !trimmed.Contains('=')) continue;
            var idx = trimmed.IndexOf('=');
            var key = trimmed[..idx].Trim();
            var val = trimmed[(idx + 1)..].Trim();
            props[key] = val;
        }
        return props;
    }

    public static void SaveProperties(string serverDir, IDictionary<string, string> properties)
    {
        var file = Path.Combine(serverDir, "server.properties");
        var existingLines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
        var writtenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var newLines = new List<string>();
        foreach (var line in existingLines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#") || !trimmed.Contains('='))
            {
                newLines.Add(line);
                continue;
            }

            var idx = trimmed.IndexOf('=');
            var key = trimmed[..idx].Trim();
            if (properties.TryGetValue(key, out var val))
            {
                newLines.Add($"{key}={val}");
                writtenKeys.Add(key);
            }
            else
            {
                newLines.Add(line);
                writtenKeys.Add(key);
            }
        }

        foreach (var kvp in properties)
        {
            if (!writtenKeys.Contains(kvp.Key))
            {
                newLines.Add($"{kvp.Key}={kvp.Value}");
            }
        }

        File.WriteAllLines(file, newLines);
    }

    public static List<ServerPluginItem> GetInstalledPluginsOrMods(string serverDir)
    {
        var list = new List<ServerPluginItem>();
        try
        {
            var pluginsDir = Path.Combine(serverDir, "plugins");
            if (Directory.Exists(pluginsDir))
            {
                foreach (var f in Directory.GetFiles(pluginsDir, "*.*")
                    .Where(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                                p.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(ReadPluginOrModItem(f, true));
                }
            }

            var modsDir = Path.Combine(serverDir, "mods");
            if (Directory.Exists(modsDir))
            {
                foreach (var f in Directory.GetFiles(modsDir, "*.*")
                    .Where(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                                p.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(ReadPluginOrModItem(f, false));
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to read installed plugins/mods: {ex.Message}");
        }
        return list;
    }

    private static ServerPluginItem ReadPluginOrModItem(string filePath, bool isPlugin)
    {
        var fi = new FileInfo(filePath);
        var isEnabled = !filePath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
        var cleanFileName = isEnabled ? fi.Name : fi.Name[..^".disabled".Length];
        var fallbackName = Path.GetFileNameWithoutExtension(cleanFileName);

        string name = fallbackName;
        string version = "";
        string description = isPlugin ? "Bukkit / Spigot / Paper Plugin" : "Fabric / Forge Mod";

        try
        {
            using var zip = ZipFile.OpenRead(filePath);

            // 1. Spigot / Paper plugin.yml or paper-plugin.yml
            var pluginYml = zip.GetEntry("plugin.yml") ?? zip.GetEntry("paper-plugin.yml");
            if (pluginYml != null)
            {
                using var stream = pluginYml.Open();
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = trimmed[5..].Trim(' ', '"', '\'');
                        if (!string.IsNullOrWhiteSpace(val)) name = val;
                    }
                    else if (trimmed.StartsWith("version:", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = trimmed[8..].Trim(' ', '"', '\'');
                        if (!string.IsNullOrWhiteSpace(val)) version = val;
                    }
                    else if (trimmed.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = trimmed[12..].Trim(' ', '"', '\'');
                        if (!string.IsNullOrWhiteSpace(val)) description = val;
                    }
                }
            }
            else
            {
                // 2. Fabric mod: fabric.mod.json
                var fabricEntry = zip.GetEntry("fabric.mod.json");
                if (fabricEntry != null)
                {
                    using var stream = fabricEntry.Open();
                    using var doc = JsonDocument.Parse(stream);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString())) name = n.GetString()!;
                    if (root.TryGetProperty("version", out var v) && !string.IsNullOrWhiteSpace(v.GetString())) version = v.GetString()!;
                    if (root.TryGetProperty("description", out var d) && !string.IsNullOrWhiteSpace(d.GetString())) description = d.GetString()!;
                }
                else
                {
                    // 3. Forge / NeoForge: META-INF/mods.toml
                    var modsToml = zip.GetEntry("META-INF/mods.toml");
                    if (modsToml != null)
                    {
                        using var stream = modsToml.Open();
                        using var reader = new StreamReader(stream);
                        string? line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            var trimmed = line.Trim();
                            if (trimmed.StartsWith("displayName", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                            {
                                var val = trimmed[(trimmed.IndexOf('=') + 1)..].Trim(' ', '"', '\'');
                                if (!string.IsNullOrWhiteSpace(val)) name = val;
                            }
                            else if (trimmed.StartsWith("version", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                            {
                                var val = trimmed[(trimmed.IndexOf('=') + 1)..].Trim(' ', '"', '\'');
                                if (!string.IsNullOrWhiteSpace(val)) version = val;
                            }
                            else if (trimmed.StartsWith("description", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                            {
                                var val = trimmed[(trimmed.IndexOf('=') + 1)..].Trim(' ', '"', '\'');
                                if (!string.IsNullOrWhiteSpace(val)) description = val;
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return new ServerPluginItem
        {
            FileName = fi.Name,
            Name = name,
            Version = version,
            Description = description,
            FileSizeDisplay = FormatBytes(fi.Length),
            FullPath = fi.FullName,
            IsPlugin = isPlugin,
            IsEnabled = isEnabled
        };
    }

    public static bool TogglePluginItem(ServerPluginItem item) => TogglePluginItem(item, out _, out _);

    public static bool TogglePluginItem(ServerPluginItem item, out string? newPath, out string? error)
    {
        newPath = null;
        error = null;
        try
        {
            if (!File.Exists(item.FullPath))
            {
                error = "File does not exist.";
                return false;
            }

            if (item.IsEnabled)
            {
                newPath = item.FullPath + ".disabled";
            }
            else
            {
                newPath = item.FullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? item.FullPath[..^".disabled".Length]
                    : item.FullPath;
            }

            File.Move(item.FullPath, newPath, true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    internal static void ReplaceWorld(string preparedDir, string worldDir)
    {
        if (!Directory.Exists(worldDir))
        {
            FileRetry.MoveDirectory(preparedDir, worldDir);
            return;
        }

        // Keep the old world outside staging, including if rollback itself fails.
        var backup = $"{worldDir}.backup-{Guid.NewGuid():N}";
        FileRetry.MoveDirectory(worldDir, backup);
        try
        {
            FileRetry.MoveDirectory(preparedDir, worldDir);
        }
        catch (Exception installError)
        {
            try { FileRetry.MoveDirectory(backup, worldDir); }
            catch (Exception restoreError)
            {
                LauncherLog.Error($"World restore failed; previous world retained at '{backup}'", restoreError);
                throw new AggregateException(backup, installError, restoreError);
            }
            throw;
        }
        LauncherLog.Info($"Previous world retained at '{backup}'");
    }

    public static void ResetWorld(string serverDir, string worldName = "world")
    {
        if (string.IsNullOrWhiteSpace(worldName)) worldName = "world";
        var targets = new[]
        {
            Path.Combine(serverDir, worldName),
            Path.Combine(serverDir, $"{worldName}_nether"),
            Path.Combine(serverDir, $"{worldName}_the_end")
        };

        foreach (var t in targets)
        {
            if (Directory.Exists(t))
            {
                try { FileRetry.DeleteDirectory(t, true); } catch (Exception ex) { LauncherLog.Warn($"Could not delete world dir {t}: {ex.Message}"); }
            }
        }
    }

    public static List<ServerPlayerEntry> LoadPlayerList(string serverDir, string fileName)
    {
        var list = new List<ServerPlayerEntry>();
        var filePath = Path.Combine(serverDir, fileName);
        if (!File.Exists(filePath)) return list;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var entry = new ServerPlayerEntry();
                    if (el.TryGetProperty("name", out var n)) entry.Name = n.GetString() ?? "";
                    if (el.TryGetProperty("uuid", out var u)) entry.Uuid = u.GetString() ?? "";
                    if (el.TryGetProperty("level", out var l)) entry.Level = l.GetInt32();
                    if (el.TryGetProperty("reason", out var r)) entry.Reason = r.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(entry.Name)) list.Add(entry);
                }
            }
        }
        catch { }
        return list;
    }

    public static void SavePlayerList(string serverDir, string fileName, IEnumerable<ServerPlayerEntry> entries)
    {
        var filePath = Path.Combine(serverDir, fileName);
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var rawList = entries.Select(e => new Dictionary<string, object>
            {
                ["uuid"] = string.IsNullOrWhiteSpace(e.Uuid) ? Guid.NewGuid().ToString() : e.Uuid,
                ["name"] = e.Name,
                ["level"] = e.Level,
                ["bypassesPlayerLimit"] = e.BypassesPlayerLimit,
                ["reason"] = e.Reason
            }).ToList();
            File.WriteAllText(filePath, JsonSerializer.Serialize(rawList, options));
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to save player list {fileName}", ex);
        }
    }

    public static void GetServerMetadata(string serverDir, out string software, out string ram)
    {
        GetServerMetadata(serverDir, out software, out ram, out _, out _, out _);
    }

    public static void GetServerMetadata(string serverDir, out string software, out string ramDisplay, out int ramMb, out string javaPath, out string jvmArgs)
    {
        software = "Vanilla";
        ramMb = 4096;
        ramDisplay = "4096 MB";
        javaPath = "";
        jvmArgs = "";

        try
        {
            var runBat = Path.Combine(serverDir, "run.bat");
            if (File.Exists(runBat))
            {
                var content = File.ReadAllText(runBat);

                // Auto-sanitize on read if bare pause is still present
                if (System.Text.RegularExpressions.Regex.IsMatch(content, @"(?m)^\s*pause\s*$"))
                {
                    content = System.Text.RegularExpressions.Regex.Replace(content, @"(?m)^\s*pause\s*$", "if %ERRORLEVEL% NEQ 0 pause");
                    try { File.WriteAllText(runBat, content); } catch { }
                }

                // RAM in MB or GB
                var mRamMb = System.Text.RegularExpressions.Regex.Match(content, @"-Xmx(\d+)[mM]");
                if (mRamMb.Success && int.TryParse(mRamMb.Groups[1].Value, out var mb))
                {
                    ramMb = mb;
                    ramDisplay = $"{mb} MB";
                }
                else
                {
                    var mRam = System.Text.RegularExpressions.Regex.Match(content, @"-Xmx(\d+)[gG]");
                    if (mRam.Success && int.TryParse(mRam.Groups[1].Value, out var gb))
                    {
                        ramMb = gb * 1024;
                        ramDisplay = $"{ramMb} MB";
                    }
                }

                // Java path
                var mJava = System.Text.RegularExpressions.Regex.Match(content, @"(?:^|\r?\n)(?:""([^""]+)""|([^\s\r\n]+java(?:\.exe)?))\s+");
                if (mJava.Success)
                {
                    javaPath = !string.IsNullOrEmpty(mJava.Groups[1].Value) ? mJava.Groups[1].Value : mJava.Groups[2].Value;
                }

                // JVM args: capture full flags from java command line
                var jarIdx = content.IndexOf("-jar", StringComparison.OrdinalIgnoreCase);
                if (jarIdx > 0)
                {
                    int flagsStart = -1;
                    if (mJava.Success)
                    {
                        flagsStart = mJava.Index + mJava.Length;
                    }
                    else
                    {
                        var javaKeyword = content.IndexOf("java", StringComparison.OrdinalIgnoreCase);
                        if (javaKeyword >= 0 && javaKeyword < jarIdx)
                        {
                            flagsStart = javaKeyword + 4;
                            if (content.Length > flagsStart && content.Substring(flagsStart).StartsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                flagsStart += 4;
                        }
                    }

                    if (flagsStart >= 0 && flagsStart < jarIdx)
                    {
                        var rawArgs = content.Substring(flagsStart, jarIdx - flagsStart).Trim();
                        if (!string.IsNullOrWhiteSpace(rawArgs))
                        {
                            jvmArgs = rawArgs;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(jvmArgs))
                {
                    jvmArgs = ServerCreatorService.BuildDefaultServerJvmArgs(ramMb);
                }

                var mSoft = System.Text.RegularExpressions.Regex.Match(content, @"Starting Minecraft Server \(([^)]+)\)");
                if (mSoft.Success)
                {
                    software = NormalizeSoftwareName(mSoft.Groups[1].Value);
                    return;
                }
            }

            if (File.Exists(Path.Combine(serverDir, "purpur.yml"))) software = "Purpur";
            else if (File.Exists(Path.Combine(serverDir, "paper-global.yml")) || File.Exists(Path.Combine(serverDir, "paper.yml"))) software = "Paper";
            else if (File.Exists(Path.Combine(serverDir, "spigot.yml"))) software = "Spigot";
            else if (File.Exists(Path.Combine(serverDir, "fabric-server-launch.jar"))) software = "Fabric";
        }
        catch { }
    }

    public static List<ServerNetworkEndpoint> GetLocalNetworkEndpoints(int port = 25565)
    {
        var result = new List<ServerNetworkEndpoint>();
        result.Add(new ServerNetworkEndpoint($"Localhost ({port})", $"localhost:{port}", "Local"));

        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToList();

            foreach (var ni in interfaces)
            {
                var ipProps = ni.GetIPProperties();
                var unicastIpv4 = ipProps.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !System.Net.IPAddress.IsLoopback(u.Address))
                    .Select(u => u.Address.ToString())
                    .ToList();

                foreach (var ip in unicastIpv4)
                {
                    string typeName;
                    var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();

                    if (desc.Contains("tailscale") || ip.StartsWith("100."))
                        typeName = "Tailscale";
                    else if (desc.Contains("radmin") || ip.StartsWith("26."))
                        typeName = "Radmin VPN";
                    else if (desc.Contains("hamachi"))
                        typeName = "Hamachi";
                    else if (desc.Contains("playit"))
                        typeName = "Playit.gg";
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        typeName = "Wi-Fi (LAN)";
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                        typeName = "Ethernet (LAN)";
                    else
                        typeName = "LAN";

                    var label = $"{typeName} ({ip}:{port})";
                    result.Add(new ServerNetworkEndpoint(label, $"{ip}:{port}", typeName));
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to scan network interfaces", ex);
        }

        return result;
    }

    public static void SanitizeAndConfigureRunBat(string serverDir, string? javaExePath = null, int? ramMb = null, string? customJvmArgs = null)
    {
        try
        {
            var batPath = Path.Combine(serverDir, "run.bat");
            if (!File.Exists(batPath)) return;
            var text = File.ReadAllText(batPath);

            // 1. Stopping hang fix: ensure bare pause is replaced by errorlevel condition
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"(?m)^\s*pause\s*$",
                "if %ERRORLEVEL% NEQ 0 pause");

            // 2. Update Java executable path if specified
            if (!string.IsNullOrWhiteSpace(javaExePath))
            {
                text = System.Text.RegularExpressions.Regex.Replace(
                    text,
                    @"(^|\r?\n)(?:""[^""]+""|java)(\s+)",
                    $"$1\"{javaExePath}\"$2",
                    System.Text.RegularExpressions.RegexOptions.Multiline);
            }

            // 3. Update RAM in MB if specified
            if (ramMb.HasValue && ramMb.Value > 0)
            {
                var mb = ramMb.Value;
                var minMb = Math.Max(512, mb / 2);
                text = System.Text.RegularExpressions.Regex.Replace(text, @"-Xms\d+[gGmM]", $"-Xms{minMb}M");
                text = System.Text.RegularExpressions.Regex.Replace(text, @"-Xmx\d+[gGmM]", $"-Xmx{mb}M");
            }

            // 4. Update custom JVM arguments if specified.
            // RAM flags inside custom args are stripped first: canonical -Xms/-Xmx
            // (step 3) are the single source of truth, otherwise run.bat ends up
            // with duplicate -Xmx flags and the stale one wins.
            if (customJvmArgs != null)
            {
                var jarIndex = text.IndexOf("-jar", StringComparison.OrdinalIgnoreCase);
                if (jarIndex > 0)
                {
                    var xmxMatch = System.Text.RegularExpressions.Regex.Match(text, @"-Xmx\d+[gGmM]");
                    if (xmxMatch.Success && xmxMatch.Index < jarIndex)
                    {
                        var before = text[..(xmxMatch.Index + xmxMatch.Length)];
                        var after = text[jarIndex..];
                        var cleanCustom = ServerPropertiesRules.StripRamFlags(customJvmArgs);
                        var jvmPart = string.IsNullOrWhiteSpace(cleanCustom) ? " " : $" {cleanCustom} ";
                        text = before + jvmPart + after;
                    }
                }
            }

            File.WriteAllText(batPath, text);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to configure run.bat: {ex.Message}");
        }
    }

    public static void EnsureRunBatJava(string serverDir, string javaExePath)
    {
        SanitizeAndConfigureRunBat(serverDir, javaExePath: javaExePath);
    }

    /// <summary>
    /// Reads the game version written into run.bat at creation time
    /// ("Starting Minecraft Server (1.21.4 - Paper)"). Returns "" if unknown.
    /// Used for version-gated server.properties validation.
    /// </summary>
    public static string GetServerVersion(string serverDir) => GetServerIdentity(serverDir).Version;

    /// <summary>Version + core id parsed from run.bat ("1.21.4 - paper").</summary>
    public static (string Version, string Software) GetServerIdentity(string serverDir)
    {
        try
        {
            var runBat = Path.Combine(serverDir, "run.bat");
            if (!File.Exists(runBat)) return ("", "");
            var content = File.ReadAllText(runBat);
            var m = System.Text.RegularExpressions.Regex.Match(content, @"Starting Minecraft Server \(([^)]+)\)");
            if (!m.Success) return ("", "");
            var inner = m.Groups[1].Value;
            var dash = inner.IndexOf(" - ", StringComparison.Ordinal);
            var version = (dash >= 0 ? inner[..dash] : inner).Trim();
            var software = dash >= 0 ? inner[(dash + 3)..].Trim() : "";
            if (!ServerPropertiesRules.TryParseRelease(version, out _, out _, out _))
                version = "";
            return (version, software);
        }
        catch { return ("", ""); }
    }

    public static string NormalizeSoftwareName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Vanilla";
        var s = raw.Trim();
        // run.bat stores "1.21.4 - paper": strip a leading version part.
        var dash = s.IndexOf(" - ", StringComparison.Ordinal);
        if (dash >= 0) s = s[(dash + 3)..].Trim();
        return s.ToLowerInvariant() switch
        {
            "vanilla" => "Vanilla",
            "paper" => "Paper",
            "purpur" => "Purpur",
            "spigot" => "Spigot",
            "fabric" => "Fabric",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            _ when s.Length == 0 => "Vanilla",
            _ => char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant()
        };
    }
}
