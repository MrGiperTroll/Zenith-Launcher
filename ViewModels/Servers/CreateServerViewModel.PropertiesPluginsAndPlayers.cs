using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Server properties visual editor (version-gated fields), plugins/mods
/// installation and conflict audit, and player list / online players management.
/// </summary>
public partial class CreateServerViewModel
{
    [ObservableProperty] private int _playersSubTab; // 0=Online, 1=Ops, 2=Whitelist, 3=Bans
    [ObservableProperty] private string _newPlayerName = "";
    [ObservableProperty] private string _configStatusMessage = "";

    // server.properties Visual Editor Fields (22 parameters)
    [ObservableProperty] private string _propsPort = "25565";
    [ObservableProperty] private string _propsMotd = "A Minecraft Server";
    [ObservableProperty] private string _propsGamemode = "survival";
    [ObservableProperty] private string _propsDifficulty = "easy";
    [ObservableProperty] private bool _propsPvp = true;
    [ObservableProperty] private int _propsSpawnProtection = 16;
    [ObservableProperty] private bool _propsCommandBlocks = true;
    [ObservableProperty] private bool _propsAllowFlight;
    [ObservableProperty] private int _propsViewDistance = 10;
    [ObservableProperty] private int _propsSimulationDistance = 10;
    [ObservableProperty] private bool _propsWhitelist;
    [ObservableProperty] private bool _propsHardcore;
    [ObservableProperty] private int _propsMaxPlayers = 20;
    [ObservableProperty] private bool _propsOnlineMode = false;
    [ObservableProperty] private bool _propsForceGamemode = false;
    [ObservableProperty] private bool _propsRequireResourcePack = false;
    [ObservableProperty] private string _propsResourcePack = "";
    [ObservableProperty] private string _propsResourcePackPrompt = "";
    [ObservableProperty] private string _propsLevelName = "world";
    [ObservableProperty] private bool _propsGenerateStructures = true;
    [ObservableProperty] private bool _propsSpawnAnimals = true;
    [ObservableProperty] private bool _propsSpawnMonsters = true;
    [ObservableProperty] private bool _propsAllowNether = true;
    [ObservableProperty] private int _propsEntityBroadcastRangePercentage = 100;

    [ObservableProperty] private string _pluginsTabTitle = L10n.T("cs_tab_plugins_simple");
    [ObservableProperty] private bool _isPluginsTabVisible = true;
    public bool IsPluginsPanelVisible => IsPluginsTab && IsPluginsTabVisible;

    public string[] GamemodeOptions { get; } = { "survival", "creative", "adventure", "spectator" };
    public string[] DifficultyOptions { get; } = { "peaceful", "easy", "normal", "hard" };

    // Version-gated server.properties visibility (dynamic per game version).
    [ObservableProperty] private string _serverMinecraftVersion = "";
    [ObservableProperty] private bool _isSimulationDistanceVisible = true;
    [ObservableProperty] private bool _isRequireResourcePackVisible = true;
    [ObservableProperty] private bool _isResourcePackPromptVisible = true;
    [ObservableProperty] private bool _isEntityBroadcastRangeVisible = true;

    public ObservableCollection<ServerPluginItem> InstalledPlugins { get; } = new();
    [ObservableProperty] private string _pluginAuditMessage = "";

    public ObservableCollection<ServerPlayerEntry> OpsList { get; } = new();
    public ObservableCollection<ServerPlayerEntry> WhitelistList { get; } = new();
    public ObservableCollection<ServerPlayerEntry> BansList { get; } = new();
    public ObservableCollection<string> OnlinePlayers { get; } = new();

    public bool IsOnlinePlayersSubTab => PlayersSubTab == 0;
    public bool IsOpsSubTab => PlayersSubTab == 1;
    public bool IsWhitelistSubTab => PlayersSubTab == 2;
    public bool IsBansSubTab => PlayersSubTab == 3;

    partial void OnPlayersSubTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsOnlinePlayersSubTab));
        OnPropertyChanged(nameof(IsOpsSubTab));
        OnPropertyChanged(nameof(IsWhitelistSubTab));
        OnPropertyChanged(nameof(IsBansSubTab));
        if (value == 0)
        {
            _ = RefreshOnlinePlayersAsync();
        }
    }

    public void UpdateVersionGatedVisibility()
    {
        var v = ServerMinecraftVersion;
        IsSimulationDistanceVisible = ServerPropertiesRules.IsSupported(ServerPropertiesRules.SimulationDistance, v);
        IsRequireResourcePackVisible = ServerPropertiesRules.IsSupported(ServerPropertiesRules.RequireResourcePack, v);
        IsResourcePackPromptVisible = ServerPropertiesRules.IsResourcePackPromptSupported(v);
        IsEntityBroadcastRangeVisible = ServerPropertiesRules.IsSupported(ServerPropertiesRules.EntityBroadcastRange, v);
    }

    /// <summary>
    /// "Plugins" by default, "Mods" on modded cores (Forge / NeoForge / Fabric).
    /// Hidden entirely on Vanilla, which supports neither.
    /// </summary>
    public void UpdatePluginsTabTitle()
    {
        var s = ServerSoftwareDisplay ?? "";
        bool modded = s.Contains("forge", StringComparison.OrdinalIgnoreCase)
            || s.Contains("fabric", StringComparison.OrdinalIgnoreCase);
        bool vanilla = s.Contains("vanilla", StringComparison.OrdinalIgnoreCase);
        PluginsTabTitle = L10n.T(modded ? "cs_tab_mods" : "cs_tab_plugins_simple");
        IsPluginsTabVisible = !vanilla;
        OnPropertyChanged(nameof(IsPluginsPanelVisible));
        if (!IsPluginsTabVisible && SelectedTab == 2)
            SelectedTab = 0;
    }

    private void ApplyLoadedProperties(Dictionary<string, string> props)
    {
        if (props.TryGetValue("server-port", out var port)) PropsPort = port;
        if (props.TryGetValue("motd", out var motd)) PropsMotd = motd;
        if (props.TryGetValue("gamemode", out var gm)) PropsGamemode = gm.ToLowerInvariant();
        if (props.TryGetValue("difficulty", out var diff)) PropsDifficulty = diff.ToLowerInvariant();
        if (props.TryGetValue("pvp", out var pvp) && bool.TryParse(pvp, out var bPvp)) PropsPvp = bPvp;
        if (props.TryGetValue("spawn-protection", out var sp) && int.TryParse(sp, out var iSp)) PropsSpawnProtection = iSp;
        if (props.TryGetValue("enable-command-block", out var cb) && bool.TryParse(cb, out var bCb)) PropsCommandBlocks = bCb;
        if (props.TryGetValue("allow-flight", out var af) && bool.TryParse(af, out var bAf)) PropsAllowFlight = bAf;
        if (props.TryGetValue("view-distance", out var vd) && int.TryParse(vd, out var iVd)) PropsViewDistance = iVd;
        if (props.TryGetValue("simulation-distance", out var sd) && int.TryParse(sd, out var iSd)) PropsSimulationDistance = iSd;
        if (props.TryGetValue("white-list", out var wl) && bool.TryParse(wl, out var bWl)) PropsWhitelist = bWl;
        if (props.TryGetValue("hardcore", out var hc) && bool.TryParse(hc, out var bHc)) PropsHardcore = bHc;
        if (props.TryGetValue("max-players", out var mp) && int.TryParse(mp, out var iMp)) PropsMaxPlayers = iMp;
        if (props.TryGetValue("online-mode", out var om) && bool.TryParse(om, out var bOm)) PropsOnlineMode = bOm;
        if (props.TryGetValue("force-gamemode", out var fg) && bool.TryParse(fg, out var bFg)) PropsForceGamemode = bFg;
        if (props.TryGetValue("require-resource-pack", out var rrp) && bool.TryParse(rrp, out var bRrp)) PropsRequireResourcePack = bRrp;
        if (props.TryGetValue("resource-pack", out var rp)) PropsResourcePack = rp;
        if (props.TryGetValue("resource-pack-prompt", out var rpp)) PropsResourcePackPrompt = rpp;
        if (props.TryGetValue("level-name", out var ln)) PropsLevelName = ln;
        if (props.TryGetValue("generate-structures", out var gs) && bool.TryParse(gs, out var bGs)) PropsGenerateStructures = bGs;
        if (props.TryGetValue("spawn-animals", out var sa) && bool.TryParse(sa, out var bSa)) PropsSpawnAnimals = bSa;
        if (props.TryGetValue("spawn-monsters", out var sm) && bool.TryParse(sm, out var bSm)) PropsSpawnMonsters = bSm;
        if (props.TryGetValue("allow-nether", out var an) && bool.TryParse(an, out var bAn)) PropsAllowNether = bAn;
        if (props.TryGetValue("entity-broadcast-range-percentage", out var eb) && int.TryParse(eb, out var iEb)) PropsEntityBroadcastRangePercentage = iEb;
    }

    [RelayCommand]
    public void SaveProperties()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory) || !Directory.Exists(ActiveServerDirectory))
            return;

        if (!int.TryParse(PropsPort, out var portNum) || portNum < 1 || portNum > 65535)
        {
            ConfigStatusMessage = L10n.T("cs_invalid_port");
            return;
        }

        var dict = new Dictionary<string, string>
        {
            ["server-port"] = PropsPort,
            ["motd"] = PropsMotd,
            ["gamemode"] = PropsGamemode,
            ["difficulty"] = PropsDifficulty,
            ["pvp"] = PropsPvp ? "true" : "false",
            ["spawn-protection"] = PropsSpawnProtection.ToString(),
            ["enable-command-block"] = PropsCommandBlocks ? "true" : "false",
            ["allow-flight"] = PropsAllowFlight ? "true" : "false",
            ["view-distance"] = PropsViewDistance.ToString(),
            ["simulation-distance"] = PropsSimulationDistance.ToString(),
            ["white-list"] = PropsWhitelist ? "true" : "false",
            ["hardcore"] = PropsHardcore ? "true" : "false",
            ["max-players"] = PropsMaxPlayers.ToString(),
            ["online-mode"] = PropsOnlineMode ? "true" : "false",
            ["force-gamemode"] = PropsForceGamemode ? "true" : "false",
            ["spawn-animals"] = PropsSpawnAnimals ? "true" : "false",
            ["spawn-monsters"] = PropsSpawnMonsters ? "true" : "false",
            ["allow-nether"] = PropsAllowNether ? "true" : "false",
            ["entity-broadcast-range-percentage"] = PropsEntityBroadcastRangePercentage.ToString(),
            ["require-resource-pack"] = PropsRequireResourcePack ? "true" : "false",
            ["resource-pack"] = PropsResourcePack ?? "",
            ["resource-pack-prompt"] = PropsResourcePackPrompt ?? ""
        };

        ServerCreatorService.SaveProperties(ActiveServerDirectory, dict);
        if (!string.IsNullOrWhiteSpace(PropsServerName) && PropsServerName != SelectedServerName)
        {
            CommitRenameDirect(PropsServerName);
        }
        ConfigStatusMessage = L10n.T("cs_save_props") + "!";
        RefreshNetworkEndpoints();
    }

    /// <summary>Scans plugins/ or mods/ for duplicate ids.</summary>
    [RelayCommand]
    public async Task AuditPluginsAsync()
    {
        PluginAuditMessage = "";
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory) || !Directory.Exists(ActiveServerDirectory))
            return;
        var dir = await Task.Run(() =>
        {
            var mods = Path.Combine(ActiveServerDirectory, "mods");
            var plugins = Path.Combine(ActiveServerDirectory, "plugins");
            if (Directory.Exists(mods)) return mods;
            return plugins;
        });
        var conflicts = await Task.Run(() => ModConflictAudit.AnalyzeDirectory(dir));
        if (conflicts.Count == 0)
        {
            PluginAuditMessage = L10n.T("mods_audit_ok");
            return;
        }
        var lines = conflicts.Select(c =>
            $"• {c.ModId}: {string.Join(", ", c.Files)} — {c.Hint}");
        PluginAuditMessage = string.Format(L10n.T("mods_audit_found"), conflicts.Count)
            + "\n" + string.Join("\n", lines);
    }

    /// <summary>A jar truncated by a dropped download still opens; only reading
    /// its directory tells a broken mod/plugin from a working one.</summary>
    private static bool IsReadableJar(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count == 0) return false;
            foreach (var entry in zip.Entries)
            {
                using var _ = entry.Open();
            }
            return true;
        }
        catch { return false; }
    }

    // Plugins & Mods Management
    [RelayCommand]
    public void TogglePlugin(ServerPluginItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;
        try
        {
            ServerCreatorService.TogglePluginItem(item);
            InstalledPlugins.Clear();
            foreach (var p in ServerCreatorService.GetInstalledPluginsOrMods(ActiveServerDirectory))
            {
                InstalledPlugins.Add(p);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to toggle plugin {item.Name}", ex);
        }
    }

    [RelayCommand]
    public void DeletePlugin(ServerPluginItem item)
    {
        try
        {
            if (File.Exists(item.FullPath))
            {
                File.Delete(item.FullPath);
            }
            InstalledPlugins.Remove(item);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to delete plugin/mod {item.Name}: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task AddPluginJarAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;

        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("cs_select_plugin_jar"),
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(L10n.T("ft_jar_file"))
                {
                    Patterns = new[] { "*.jar" }
                }
            }
        });

        if (files.Count == 0) return;

        var modsDir = Path.Combine(ActiveServerDirectory, "mods");
        var pluginsDir = Path.Combine(ActiveServerDirectory, "plugins");
        var targetFolder = Directory.Exists(modsDir) ? modsDir : pluginsDir;
        Directory.CreateDirectory(targetFolder);

        foreach (var file in files)
        {
            try
            {
                var localPath = file.Path.LocalPath;
                var destPath = Path.Combine(targetFolder, Path.GetFileName(localPath));
                File.Copy(localPath, destPath, true);
                // A jar cut short by a dropped download still copies fine and
                // then crashes the server — reject it at the door instead.
                if (!IsReadableJar(destPath))
                {
                    try { File.Delete(destPath); } catch { }
                    FileOperationStatus = L10n.T("cs_bad_jar");
                    LauncherLog.Warn($"Rejected broken jar {file.Name}");
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to copy jar {file.Name}", ex);
            }
        }

        InstalledPlugins.Clear();
        foreach (var p in ServerCreatorService.GetInstalledPluginsOrMods(ActiveServerDirectory))
        {
            InstalledPlugins.Add(p);
        }
    }

    [RelayCommand]
    public void OpenPluginsFolder()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;

        var pluginsDir = Path.Combine(ActiveServerDirectory, "plugins");
        var modsDir = Path.Combine(ActiveServerDirectory, "mods");
        var dirToOpen = Directory.Exists(pluginsDir) ? pluginsDir : Directory.Exists(modsDir) ? modsDir : ActiveServerDirectory;
        try
        {
            FolderOpener.EnsureAndOpen(dirToOpen);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to open plugins folder", ex);
        }
    }

    // Players Management
    [RelayCommand]
    public void SelectPlayersSubTab(string tabIndex)
    {
        if (int.TryParse(tabIndex, out var idx))
        {
            PlayersSubTab = idx;
        }
    }

    [RelayCommand]
    public async Task RefreshOnlinePlayersAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory) || !Directory.Exists(ActiveServerDirectory))
            return;

        try
        {
            await Task.Run(() =>
            {
                var logFile = Path.Combine(ActiveServerDirectory, "logs", "latest.log");
                var online = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (File.Exists(logFile))
                {
                    try
                    {
                        using var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = new StreamReader(fs);
                        string? line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            int leftIdx = line.IndexOf(" left the game", StringComparison.OrdinalIgnoreCase);
                            if (leftIdx > 0)
                            {
                                int colonIdx = line.IndexOf("]: ", StringComparison.Ordinal);
                                int start = colonIdx > 0 ? colonIdx + 3 : 0;
                                if (leftIdx > start)
                                {
                                    var name = line.Substring(start, leftIdx - start).Trim();
                                    online.Remove(name);
                                    continue;
                                }
                            }

                            int lostIdx = line.IndexOf(" lost connection:", StringComparison.OrdinalIgnoreCase);
                            if (lostIdx > 0)
                            {
                                int colonIdx = line.IndexOf("]: ", StringComparison.Ordinal);
                                int start = colonIdx > 0 ? colonIdx + 3 : 0;
                                if (lostIdx > start)
                                {
                                    var name = line.Substring(start, lostIdx - start).Trim();
                                    online.Remove(name);
                                    continue;
                                }
                            }

                            int joinedIdx = line.IndexOf(" joined the game", StringComparison.OrdinalIgnoreCase);
                            if (joinedIdx > 0)
                            {
                                int colonIdx = line.IndexOf("]: ", StringComparison.Ordinal);
                                int start = colonIdx > 0 ? colonIdx + 3 : 0;
                                if (joinedIdx > start)
                                {
                                    var name = line.Substring(start, joinedIdx - start).Trim();
                                    if (!string.IsNullOrEmpty(name))
                                        online.Add(name);
                                    continue;
                                }
                            }

                            int loggedInIdx = line.IndexOf(" logged in with entity id", StringComparison.OrdinalIgnoreCase);
                            if (loggedInIdx > 0)
                            {
                                int colonIdx = line.IndexOf("]: ", StringComparison.Ordinal);
                                int start = colonIdx > 0 ? colonIdx + 3 : 0;
                                if (loggedInIdx > start)
                                {
                                    var segment = line.Substring(start, loggedInIdx - start).Trim();
                                    int bracketIdx = segment.IndexOf('[');
                                    var name = (bracketIdx > 0 ? segment.Substring(0, bracketIdx) : segment).Trim();
                                    if (!string.IsNullOrEmpty(name))
                                        online.Add(name);
                                    continue;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // File might be busy
                    }
                }

                Dispatcher.UIThread.Post(() =>
                {
                    OnlinePlayers.Clear();
                    foreach (var p in online)
                    {
                        OnlinePlayers.Add(p);
                    }
                });
            });
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    public void AddPlayer()
    {
        if (string.IsNullOrWhiteSpace(NewPlayerName) || string.IsNullOrWhiteSpace(ActiveServerDirectory))
            return;

        var trimmed = NewPlayerName.Trim();
        NewPlayerName = "";

        // PlayersSubTab: 0=Online (read-only), 1=Ops, 2=Whitelist, 3=Bans.
        switch (PlayersSubTab)
        {
            case 1:
                if (!OpsList.Any(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    OpsList.Add(new ServerPlayerEntry { Name = trimmed, Level = 4 });
                    ServerCreatorService.SavePlayerList(ActiveServerDirectory, "ops.json", OpsList);
                }
                break;
            case 2:
                if (!WhitelistList.Any(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    WhitelistList.Add(new ServerPlayerEntry { Name = trimmed });
                    ServerCreatorService.SavePlayerList(ActiveServerDirectory, "whitelist.json", WhitelistList);
                }
                break;
            case 3:
                if (!BansList.Any(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    BansList.Add(new ServerPlayerEntry { Name = trimmed, Reason = "Banned by operator." });
                    ServerCreatorService.SavePlayerList(ActiveServerDirectory, "banned-players.json", BansList);
                }
                break;
        }
    }

    [RelayCommand]
    public void RemovePlayer(ServerPlayerEntry entry)
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;

        switch (PlayersSubTab)
        {
            case 1:
                OpsList.Remove(entry);
                ServerCreatorService.SavePlayerList(ActiveServerDirectory, "ops.json", OpsList);
                break;
            case 2:
                WhitelistList.Remove(entry);
                ServerCreatorService.SavePlayerList(ActiveServerDirectory, "whitelist.json", WhitelistList);
                break;
            case 3:
                BansList.Remove(entry);
                ServerCreatorService.SavePlayerList(ActiveServerDirectory, "banned-players.json", BansList);
                break;
        }
    }
}
