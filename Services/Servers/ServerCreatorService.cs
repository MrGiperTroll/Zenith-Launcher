using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Services.Servers;

namespace ZenithLauncher.Services;

public record ServerSoftwareOption(string Id, string DisplayName);
public record ServerNetworkEndpoint(string Label, string Address, string TypeName);

public class ServerPluginItem
{
    public string FileName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string FileSizeDisplay { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsPlugin { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string Size => FileSizeDisplay;
    public string StatusText => IsEnabled ? "Active" : "Disabled";
    public string ToggleButtonText => IsEnabled ? L10n.T("cs_plugin_disable") : L10n.T("cs_plugin_enable");

    public ServerPluginItem() { }
    public ServerPluginItem(string fileName, string fileSizeDisplay, string fullPath, bool isPlugin)
    {
        FileName = fileName;
        Name = Path.GetFileNameWithoutExtension(fileName);
        FileSizeDisplay = fileSizeDisplay;
        FullPath = fullPath;
        IsPlugin = isPlugin;
        IsEnabled = !fullPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
    }
}

public class ServerFileItem
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long SizeBytes { get; set; }
    public string SizeDisplay { get; set; } = "";
    public string ModifiedDisplay { get; set; } = "";
    public string IconKind { get; set; } = "file";
    public string IconData { get; set; } = "";
    public string IconColor { get; set; } = "#9CA3AF";
}

public class ServerPlayerEntry
{
    public string Uuid { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public int Level { get; set; } = 4;
    public bool BypassesPlayerLimit { get; set; } = false;
    public string Reason { get; set; } = "Banned by an operator.";
    public string Expires { get; set; } = "forever";
}

/// <summary>
/// Coordinates local Minecraft server creation, lifecycle operations, and exposes
/// compatibility facades over the focused Services.Servers modules.
/// </summary>
public class ServerCreatorService
{
    public static string DefaultServersDirectory => Path.Combine(ZenithPaths.AppDataDir, "servers");

    /// <summary>
    /// Battle-tested G1GC tuning for Minecraft servers (Aikar's flags, trimmed
    /// to version-agnostic options). Used as the default JVM flags for created
    /// servers; a player's custom flags always win.
    /// </summary>
    public static readonly string[] ServerGcFlags =
    {
        "-XX:+UseG1GC",
        "-XX:+ParallelRefProcEnabled",
        "-XX:MaxGCPauseMillis=200",
        "-XX:+UnlockExperimentalVMOptions",
        "-XX:+DisableExplicitGC",
        "-XX:G1NewSizePercent=30",
        "-XX:G1MaxNewSizePercent=40",
        "-XX:G1HeapRegionSize=8M",
        "-XX:G1ReservePercent=20",
        "-XX:InitiatingHeapOccupancyPercent=15"
    };

    public static string BuildDefaultServerJvmArgs(int ramMb)
    {
        if (ramMb <= 0) ramMb = 4096;
        var minMb = Math.Max(512, ramMb / 2);
        return $"-Xms{minMb}M -Xmx{ramMb}M " + string.Join(" ", ServerGcFlags);
    }

    public static IReadOnlyList<ServerSoftwareOption> AvailableSoftware =>
        ServerSoftwareCatalog.AvailableSoftware;

    public static IReadOnlyList<ServerSoftwareOption> GetCompatibleSoftware(string mcVersion) =>
        ServerSoftwareCatalog.GetCompatibleSoftware(mcVersion);

    public static bool IsSoftwareCompatibleWithVersion(string softwareId, string mcVersion) =>
        ServerSoftwareCatalog.IsSoftwareCompatibleWithVersion(softwareId, mcVersion);

    public Task<List<string>> GetPopularReleaseVersionsAsync(CancellationToken ct = default) =>
        ServerSoftwareCatalog.GetPopularReleaseVersionsAsync(ct);

    public Task<List<string>> GetServerVersionsAsync(bool showReleases, bool showSnapshots, bool showBetas, bool showAlphas, CancellationToken ct = default) =>
        ServerSoftwareCatalog.GetServerVersionsAsync(showReleases, showSnapshots, showBetas, showAlphas, ct);

    public Task<List<string>> GetVersionsForSoftwareAsync(
        string softwareId,
        bool showReleases,
        bool showSnapshots,
        bool showBetas,
        bool showAlphas,
        CancellationToken ct = default) =>
        ServerSoftwareCatalog.GetVersionsForSoftwareAsync(softwareId, showReleases, showSnapshots, showBetas, showAlphas, ct);

    public async Task<string> CreateServerAsync(
        string serverName,
        string version,
        string software,
        int ramMb,
        int port,
        bool agreeEula,
        bool onlineMode,
        IProgress<(string Status, double Percent)>? progress = null,
        CancellationToken ct = default,
        string? loaderBuild = null)
    {
        // Safe conversion if caller accidentally passed GB <= 64
        if (ramMb <= 64 && ramMb > 0) ramMb *= 1024;
        if (ramMb < 512) ramMb = 4096;

        var safeName = string.Join("_", serverName.Split(Path.GetInvalidFileNameChars())).Trim();
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "MinecraftServer";

        var targetDir = Path.Combine(DefaultServersDirectory, safeName);
        Directory.CreateDirectory(targetDir);

        progress?.Report(("Resolving server download...", 10));

        var serverJarPath = Path.Combine(targetDir, "server.jar");
        await ServerInstallers.InstallServerCoreAsync(software, version, serverJarPath, progress, ct, loaderBuild);

        progress?.Report(("Configuring server files...", 90));

        // 1. EULA
        var eulaPath = Path.Combine(targetDir, "eula.txt");
        await File.WriteAllTextAsync(eulaPath,
            "# By changing the setting below to TRUE you are indicating your agreement to our EULA (https://aka.ms/MinecraftEULA).\n" +
            $"# Created by Zenith Launcher on {DateTime.UtcNow:u}\n" +
            $"eula={(agreeEula ? "true" : "false")}\n", ct);

        // 2. server.properties
        var propsPath = Path.Combine(targetDir, "server.properties");
        if (!File.Exists(propsPath))
        {
            var props =
                $"# Minecraft server properties\n" +
                $"# Created by Zenith Launcher\n" +
                $"server-port={port}\n" +
                $"motd={serverName} (Zenith Launcher)\n" +
                $"online-mode={(onlineMode ? "true" : "false")}\n" +
                $"gamemode=survival\n" +
                $"difficulty=normal\n" +
                $"max-players=20\n" +
                $"view-distance=10\n" +
                $"simulation-distance=10\n" +
                $"white-list=false\n" +
                $"enable-command-block=false\n" +
                $"spawn-protection=16\n";
            await File.WriteAllTextAsync(propsPath, props, ct);
        }

        // 3. run.bat (Windows batch file)
        var runBatPath = Path.Combine(targetDir, "run.bat");
        var resolvedJava = JavaVersionHelper.FindOrResolveServerJava(targetDir, version, out _);
        var javaCmd = string.IsNullOrWhiteSpace(resolvedJava) ? "java" : $"\"{resolvedJava}\"";

        if (!File.Exists(runBatPath))
        {
            var runBat =
                "@echo off\r\n" +
                $"title Minecraft Server - {serverName}\r\n" +
                $"echo Starting Minecraft Server ({version} - {software})...\r\n" +
                $"{javaCmd} {BuildDefaultServerJvmArgs(ramMb)} -jar server.jar nogui\r\n" +
                "if %ERRORLEVEL% NEQ 0 pause\r\n";
            await File.WriteAllTextAsync(runBatPath, runBat, ct);
        }
        else
        {
            SanitizeAndConfigureRunBat(targetDir, javaExePath: resolvedJava, ramMb: ramMb);
        }

        // 4. run.sh (Linux / macOS shell script)
        var runShPath = Path.Combine(targetDir, "run.sh");
        if (!File.Exists(runShPath))
        {
            var runSh =
                "#!/bin/bash\n" +
                $"echo \"Starting Minecraft Server ({version} - {software})...\"\n" +
                $"java {BuildDefaultServerJvmArgs(ramMb)} -jar server.jar nogui\n";
            await File.WriteAllTextAsync(runShPath, runSh, ct);
        }

        progress?.Report(("Server ready!", 100));
        return targetDir;
    }

    public static void DeleteServer(string serverDir)
    {
        if (string.IsNullOrWhiteSpace(serverDir) || !Directory.Exists(serverDir)) return;
        try
        {
            FileRetry.DeleteDirectory(serverDir, true);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to delete server directory {serverDir}", ex);
            throw;
        }
    }

    public static List<string> GetExistingServers()
    {
        var list = new List<string>();
        try
        {
            if (Directory.Exists(DefaultServersDirectory))
            {
                foreach (var dir in Directory.GetDirectories(DefaultServersDirectory))
                {
                    list.Add(Path.GetFileName(dir));
                }
            }
        }
        catch { }
        return list;
    }

    public static bool RenameServer(string oldName, string newName, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(newName))
        {
            error = "Server name cannot be empty.";
            return false;
        }

        var cleanNewName = string.Join("_", newName.Split(Path.GetInvalidFileNameChars())).Trim();
        if (string.IsNullOrWhiteSpace(cleanNewName))
        {
            error = "Invalid characters in server name.";
            return false;
        }

        var serversDir = DefaultServersDirectory;
        var oldDir = Path.Combine(serversDir, oldName);
        var newDir = Path.Combine(serversDir, cleanNewName);

        if (!Directory.Exists(oldDir))
        {
            error = "Source server directory does not exist.";
            return false;
        }

        if (Directory.Exists(newDir) && !oldDir.Equals(newDir, StringComparison.OrdinalIgnoreCase))
        {
            error = "A server with this name already exists.";
            return false;
        }

        try
        {
            if (!oldDir.Equals(newDir, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(oldDir, newDir);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static Dictionary<string, string> LoadProperties(string serverDir) =>
        ServerConfigAndFilesService.LoadProperties(serverDir);

    public static void SaveProperties(string serverDir, IDictionary<string, string> properties) =>
        ServerConfigAndFilesService.SaveProperties(serverDir, properties);

    public static List<ServerPluginItem> GetInstalledPluginsOrMods(string serverDir) =>
        ServerConfigAndFilesService.GetInstalledPluginsOrMods(serverDir);

    public static bool TogglePluginItem(ServerPluginItem item) =>
        ServerConfigAndFilesService.TogglePluginItem(item);

    public static bool TogglePluginItem(ServerPluginItem item, out string? newPath, out string? error) =>
        ServerConfigAndFilesService.TogglePluginItem(item, out newPath, out error);

    public static void ResetWorld(string serverDir, string worldName = "world") =>
        ServerConfigAndFilesService.ResetWorld(serverDir, worldName);

    public static List<ServerPlayerEntry> LoadPlayerList(string serverDir, string fileName) =>
        ServerConfigAndFilesService.LoadPlayerList(serverDir, fileName);

    public static void SavePlayerList(string serverDir, string fileName, IEnumerable<ServerPlayerEntry> entries) =>
        ServerConfigAndFilesService.SavePlayerList(serverDir, fileName, entries);

    public static void GetServerMetadata(string serverDir, out string software, out string ram) =>
        ServerConfigAndFilesService.GetServerMetadata(serverDir, out software, out ram);

    public static void GetServerMetadata(string serverDir, out string software, out string ramDisplay, out int ramMb, out string javaPath, out string jvmArgs) =>
        ServerConfigAndFilesService.GetServerMetadata(serverDir, out software, out ramDisplay, out ramMb, out javaPath, out jvmArgs);

    public static List<ServerNetworkEndpoint> GetLocalNetworkEndpoints(int port = 25565) =>
        ServerConfigAndFilesService.GetLocalNetworkEndpoints(port);

    public static void SanitizeAndConfigureRunBat(string serverDir, string? javaExePath = null, int? ramMb = null, string? customJvmArgs = null) =>
        ServerConfigAndFilesService.SanitizeAndConfigureRunBat(serverDir, javaExePath, ramMb, customJvmArgs);

    public static void EnsureRunBatJava(string serverDir, string javaExePath) =>
        ServerConfigAndFilesService.EnsureRunBatJava(serverDir, javaExePath);

    public static string GetServerVersion(string serverDir) =>
        ServerConfigAndFilesService.GetServerVersion(serverDir);

    public static (string Version, string Software) GetServerIdentity(string serverDir) =>
        ServerConfigAndFilesService.GetServerIdentity(serverDir);

    public static string NormalizeSoftwareName(string? raw) =>
        ServerConfigAndFilesService.NormalizeSoftwareName(raw);
}
