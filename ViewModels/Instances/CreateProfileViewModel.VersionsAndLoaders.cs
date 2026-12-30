using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Threading;
using CmlLib.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

public partial class VersionGroup : ObservableObject
{
    public string Major { get; set; } = "";
    public ObservableCollection<string> Versions { get; } = new();
    [ObservableProperty] private bool _isExpanded;
}

/// <summary>One row of the flat version list: version id plus its type tag.</summary>
public sealed record FlatVersionItem(string Name, string Kind);

/// <summary>
/// Version discovery, Mojang release-date enrichment, accordion/flat version
/// grouping, and modloader compatibility/build queries for Create Profile wizard.
/// </summary>
public partial class CreateProfileViewModel
{
    private readonly List<CachedVersionEntry> _cachedVersions = new();

    [ObservableProperty] private bool _showReleases = true;
    [ObservableProperty] private bool _showSnapshots;
    [ObservableProperty] private bool _showBetas;
    [ObservableProperty] private bool _showAlphas;
    [ObservableProperty] private string _versionSearchQuery = "";
    [ObservableProperty] private bool _useFlatVersionList;

    partial void OnShowReleasesChanged(bool value) => BuildVersionGroups();
    partial void OnShowSnapshotsChanged(bool value) => BuildVersionGroups();
    partial void OnShowBetasChanged(bool value) => BuildVersionGroups();
    partial void OnShowAlphasChanged(bool value) => BuildVersionGroups();
    partial void OnUseFlatVersionListChanged(bool value) => BuildVersionGroups();
    partial void OnVersionSearchQueryChanged(string value) => FilterVersionGroups();

    public ObservableCollection<string> AvailableVersions { get; } = new();
    public ObservableCollection<FlatVersionItem> FlatVersions { get; } = new();
    public ObservableCollection<VersionGroup> VersionGroups { get; } = new();
    public ObservableCollection<string> AvailableLoaders { get; } = new();
    public ObservableCollection<string> AvailableLoaderBuilds { get; } = new();

    private static string VersionCachePath => Path.Combine(ZenithPaths.AppDataDir, "versions_cache.json");

    private async Task LoadVersionsAsync()
    {
        try
        {
            var path = new MinecraftPath(ZenithPaths.AppDataDir);
            var launcher = new MinecraftLauncher(path);
            var versions = await LaunchService.WithManifestRetryAsync(() => launcher.GetAllVersionsAsync().AsTask());
            _cachedVersions.Clear();
            // Store the RAW type: local custom entries (modloader profiles) have no
            // Mojang type and must be classified by id shape, not forced to "release".
            foreach (var v in versions) _cachedVersions.Add(new CachedVersionEntry { Name = v.Name, Type = v.Type ?? "", ReleaseTime = "" });
            // Enrich with release dates from Mojang's manifest v2 - needed to place
            // snapshots inside the folder of the release they lead up to.
            var dates = await FetchReleaseDatesAsync();
            for (var i = 0; i < _cachedVersions.Count; i++)
                if (_cachedVersions[i].ReleaseTime.Length == 0 && dates.TryGetValue(_cachedVersions[i].Name, out var dt))
                    _cachedVersions[i].ReleaseTime = dt;
            SaveVersionCache();
            BuildVersionGroups();
        }
        catch
        {
            _cachedVersions.Clear();
            LoadVersionCache();
            if (_cachedVersions.Count == 0)
            {
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.21.1", Type = "release", ReleaseTime = "" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.20.1", Type = "release", ReleaseTime = "" });
                _cachedVersions.Add(new CachedVersionEntry { Name = "1.16.5", Type = "release", ReleaseTime = "" });
            }
            BuildVersionGroups();
        }
        // Do not auto-select version - user must click
    }

    private void SaveVersionCache()
    {
        try { AtomicFileWriter.WriteAllText(VersionCachePath, JsonSerializer.Serialize(_cachedVersions, LauncherJsonContext.Compact.ListCachedVersionEntry)); }
        catch (Exception ex) { LauncherLog.Error("Failed to save the version cache", ex); }
    }

    private void LoadVersionCache()
    {
        if (!File.Exists(VersionCachePath)) return;
        try
        {
            var cached = JsonSerializer.Deserialize(File.ReadAllText(VersionCachePath), LauncherJsonContext.Default.ListCachedVersionEntry);
            if (cached != null)
            {
                foreach (var item in cached)
                {
                    if (!string.IsNullOrWhiteSpace(item.Name))
                        _cachedVersions.Add(item);
                }
            }
        }
        catch (Exception ex) { LauncherLog.Error("Failed to read the version cache", ex); }
    }

    private static async Task<Dictionary<string, string>> FetchReleaseDatesAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var json = await WebFallback.GetStringFirstAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json").ConfigureAwait(false);
            if (json == null) return map;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("versions", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var id = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    var rt = el.TryGetProperty("releaseTime", out var rtEl) ? rtEl.GetString() : null;
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(rt))
                        map[id!] = rt!;
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to fetch Mojang manifest v2 release dates", ex);
        }
        return map;
    }

    private void BuildVersionGroups()
    {
        // Remember which folders the user had open so rebuilding the list (loader
        // switch, search, flat-mode toggle) never collapses the accordion state.
        var expandedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in VersionGroups)
            if (g.IsExpanded) expandedKeys.Add(g.Major);

        AvailableVersions.Clear();
        FlatVersions.Clear();
        VersionGroups.Clear();

        var releases = new List<(string Name, DateTimeOffset Date)>();
        var snapshots = new List<(string Name, DateTimeOffset Date)>();
        var betas = new List<(string Name, DateTimeOffset Date)>();
        var alphas = new List<(string Name, DateTimeOffset Date)>();

        // Loader profiles ("1.20.1-forge-...", "fabric-loader-...-1.21") are grouped
        // under their BASE Minecraft version folder instead of junk keys.
        var groupKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cv in _cachedVersions)
        {
            var name = cv.Name;
            var rawType = cv.Type;
            var relTime = cv.ReleaseTime;
            // Locally installed modloader profiles are launcher internals,
            // not game versions - never show them in any list.
            if (ModLoaderService.IsLoaderProfileId(name)) continue;

            var date = ParseDate(relTime);
            var entry = (name, date);

            // Trust the Mojang manifest types unconditionally - special snapshots
            // ("3D Shareware v1.34", "20w14infinite", "1.14 Pre-Release 5", "19w09a")
            // are real snapshot entries and must follow their release, never spawn
            // phantom folders. Shape-based classification applies ONLY to local
            // custom entries with no manifest type.
            switch (rawType)
            {
                case "release":
                    if (ShowReleases) releases.Add(entry);
                    break;
                case "snapshot":
                    if (ShowSnapshots) snapshots.Add(entry);
                    break;
                case "old_beta":
                    if (ShowBetas) betas.Add(entry);
                    break;
                case "old_alpha":
                    if (ShowAlphas) alphas.Add(entry);
                    break;
                default:
                    // Unknown/local entry - classify by id. Genuine custom copies of a
                    // vanilla version land in their base folder; junk stays hidden.
                    if (LooksClassicOrAlphaId(name))
                    {
                        if (ShowAlphas) alphas.Add(entry);
                    }
                    else if (TryGetBaseMcVersion(name, out var loaderBase))
                    {
                        // Modloader profile -> its base Minecraft folder.
                        if (ShowReleases) releases.Add(entry);
                        groupKey[name] = GetMajorVersion(loaderBase);
                    }
                    // anything else stays hidden
                    break;
            }
        }

        releases.Sort((a, b) => b.Date.CompareTo(a.Date)); // newest first
        var releasesAsc = releases.AsEnumerable().Reverse().ToList();

        // Snapshots live inside the folder of the release they lead up to.
        var snapshotFolders = new Dictionary<string, List<(string Name, DateTimeOffset Date)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in snapshots.OrderByDescending(s => s.Date))
        {
            var folder = ResolveSnapshotFolder(s.Name, s.Date, releasesAsc);
            if (!snapshotFolders.TryGetValue(folder, out var list))
                snapshotFolders[folder] = list = new List<(string Name, DateTimeOffset Date)>();
            list.Add(s);
        }

        var query = VersionSearchQuery?.Trim() ?? "";
        bool SupportedByLoader(string v) =>
            _loaderSupportedGames == null || _loaderSupportedGames.Contains(v);
        bool Match(string v) =>
            (query.Length == 0 || v.Contains(query, StringComparison.OrdinalIgnoreCase)) && SupportedByLoader(v);

        // Full flat ordering, newest first (also drives ResetWizard's default pick).
        foreach (var r in releases.Where(r => Match(r.Name))) AvailableVersions.Add(r.Name);
        foreach (var s in snapshots.OrderByDescending(s => s.Date).Where(s => Match(s.Name))) AvailableVersions.Add(s.Name);
        foreach (var b in betas.OrderByDescending(b => b.Date).Where(b => Match(b.Name))) AvailableVersions.Add(b.Name);
        foreach (var a in alphas.OrderByDescending(a => a.Date).Where(a => Match(a.Name))) AvailableVersions.Add(a.Name);

        if (UseFlatVersionList)
        {
            foreach (var item in FlatOrder(releases, snapshots, betas, alphas).Where(i => Match(i.Name)))
                FlatVersions.Add(item);
            OnPropertyChanged(nameof(CanCreate));
            OnPropertyChanged(nameof(CanNextStep2));
            return;
        }

        // Grouped accordion: major folders + Beta / Alpha buckets at the very bottom.
        var buckets = new Dictionary<string, List<(string Name, DateTimeOffset Date)>>(StringComparer.OrdinalIgnoreCase);
        void AddTo(string key, (string Name, DateTimeOffset Date) e)
        {
            if (!buckets.TryGetValue(key, out var l)) buckets[key] = l = new List<(string Name, DateTimeOffset Date)>();
            l.Add(e);
        }
        foreach (var r in releases.Where(r => Match(r.Name)))
            AddTo(groupKey.TryGetValue(r.Name, out var k) ? k : GetMajorVersion(r.Name), r);
        foreach (var kv in snapshotFolders)
            foreach (var s in kv.Value.Where(s => Match(s.Name)))
                AddTo(kv.Key, s);

        foreach (var key in buckets.Keys.OrderByDescending(k => k, Comparer<string>.Create(CompareMajorVersions)))
        {
            var vg = new VersionGroup { Major = key, IsExpanded = expandedKeys.Contains(key) };
            foreach (var ver in buckets[key].OrderByDescending(e => e.Date)
                         .ThenByDescending(e => e.Name, Comparer<string>.Create(CompareVersions)))
                vg.Versions.Add(ver.Name);
            VersionGroups.Add(vg);
        }
        if (betas.Any(b => Match(b.Name)))
        {
            var vg = new VersionGroup { Major = "Beta", IsExpanded = expandedKeys.Contains("Beta") };
            foreach (var b in betas.Where(b => Match(b.Name)).OrderByDescending(b => b.Date)) vg.Versions.Add(b.Name);
            VersionGroups.Add(vg);
        }
        if (alphas.Any(a => Match(a.Name)))
        {
            var vg = new VersionGroup { Major = "Alpha", IsExpanded = expandedKeys.Contains("Alpha") };
            foreach (var a in alphas.Where(a => Match(a.Name)).OrderByDescending(a => a.Date)) vg.Versions.Add(a.Name);
            VersionGroups.Add(vg);
        }
        if (expandedKeys.Count == 0 && VersionGroups.Count > 0)
        {
            VersionGroups[0].IsExpanded = true;
        }
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanNextStep2));
    }

    private static DateTimeOffset ParseDate(string iso)
        => DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : DateTimeOffset.MinValue;

    /// <summary>Single newest-first ordering used by the flat list mode.</summary>
    private static IEnumerable<FlatVersionItem> FlatOrder(
        List<(string Name, DateTimeOffset Date)> releases,
        List<(string Name, DateTimeOffset Date)> snapshots,
        List<(string Name, DateTimeOffset Date)> betas,
        List<(string Name, DateTimeOffset Date)> alphas)
    {
        foreach (var r in releases) yield return new FlatVersionItem(r.Name, "Release");
        foreach (var s in snapshots.OrderByDescending(s => s.Date)) yield return new FlatVersionItem(s.Name, "Snapshot");
        foreach (var b in betas.OrderByDescending(b => b.Date)) yield return new FlatVersionItem(b.Name, "Beta");
        foreach (var a in alphas.OrderByDescending(a => a.Date)) yield return new FlatVersionItem(a.Name, "Alpha");
    }

    private static string ResolveSnapshotFolder(string id, DateTimeOffset date, List<(string Name, DateTimeOffset Date)> releasesAsc)
    {
        // The release a snapshot leads up to is the next one chronologically.
        foreach (var r in releasesAsc)
            if (r.Date > date && date != DateTimeOffset.MinValue)
                return GetMajorVersion(r.Name);
        // Fallback without dates: leading numeric base covers "1.20.5-pre2",
        // "1.14 Pre-Release 5" and "26.3-snapshot-9".
        var m = NumericPrefixRegex.Match(id);
        if (m.Success && m.Value.Contains('.')) return GetMajorVersion(m.Value);
        return releasesAsc.Count > 0 ? GetMajorVersion(releasesAsc[releasesAsc.Count - 1].Name) : GetMajorVersion(id);
    }

    /// <summary>Classic-era ids only: a1.x / c0.x / rd-* / in-* (incl. inf-).</summary>
    private static bool LooksClassicOrAlphaId(string id)
    {
        if (id.Length < 2) return false;
        var lower = id.ToLowerInvariant();
        if (lower.StartsWith("rd-") || lower.StartsWith("in-")) return true;
        return (lower[0] == 'a' || lower[0] == 'c') && char.IsDigit(lower[1]);
    }

    private static readonly Regex NumericVersionRegex =
        new(@"\d+(?:\.\d+){1,3}", RegexOptions.Compiled);

    /// <summary>
    /// Extracts the base Minecraft version from a modloader profile id
    /// ("1.20.1-forge-47.3.0" -> 1.20.1, "fabric-loader-0.16.9-1.21.4" -> 1.21.4).
    /// The MC version is the LAST dotted number that starts with 1. or 26.
    /// </summary>
    private static bool TryGetBaseMcVersion(string id, out string baseVersion)
    {
        baseVersion = "";
        foreach (Match m in NumericVersionRegex.Matches(id))
        {
            var v = m.Value;
            if (v.StartsWith("1.", StringComparison.Ordinal) || v.StartsWith("26.", StringComparison.Ordinal))
                baseVersion = v;
        }
        return baseVersion.Length > 0;
    }

    // Live loader-support filter for the game-version selector (task: hide
    // versions unsupported by the currently chosen loader).
    private HashSet<string>? _loaderSupportedGames;
    private int _filterRequestId;
    internal Func<string, Task<HashSet<string>?>>? SupportedGamesProviderOverride { get; set; }
    internal Func<string, string, Task<List<string>>>? LoaderBuildsProviderOverride { get; set; }

    private async Task RefreshLoaderGameFilterAsync()
    {
        var requestId = ++_filterRequestId;
        var loader = SelectedLoader;
        _loaderSupportedGames = null;
        BuildVersionGroups();
        HashSet<string>? supported = null;
        if (!string.IsNullOrWhiteSpace(loader) && loader != "Vanilla")
        {
            try
            {
                if (SupportedGamesProviderOverride != null)
                    supported = await SupportedGamesProviderOverride(loader);
                else
                {
                    await _modLoaderService.InitializeDatabaseAsync().ConfigureAwait(true);
                    supported = _modLoaderService.GetCachedSupportedVersions(loader);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error($"Failed to load {loader} support list", ex);
                supported = null; // fail-open: show everything rather than an empty list
            }
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (requestId != _filterRequestId || loader != SelectedLoader) return;
            _loaderSupportedGames = supported;
            BuildVersionGroups();
            if (supported != null && !string.IsNullOrWhiteSpace(SelectedVersion) && !supported.Contains(SelectedVersion))
                SelectedVersion = "";
        });
    }

    private static string GetMajorVersion(string version)
    {
        // Only the LEADING numeric run counts ("1.14 Pre-Release 5" -> "1.14"),
        // so suffix junk can never create phantom folder keys like "1.14 Pre".
        var m = NumericPrefixRegex.Match(version);
        if (!m.Success) return version;
        var num = m.Value;

        // Handle new versioning 26.x and old 1.x
        if (num.StartsWith("26.")) return "26";
        var parts = num.Split('.');
        if (parts.Length >= 2 && parts[0] == "1") return $"{parts[0]}.{parts[1]}";
        return parts[0];
    }

    private static readonly Regex NumericPrefixRegex = new(@"^\d+(?:\.\d+)*", RegexOptions.Compiled);

    private static int CompareMajorVersions(string a, string b)
    {
        // 26 > 1.21 > 1.20 > ... > 1.7
        if (a == "26" && b != "26") return 1;
        if (b == "26" && a != "26") return -1;
        return CompareVersions(a, b);
    }

    private static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var pb = b.Split('.', '-').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var av = i < pa.Length ? pa[i] : 0;
            var bv = i < pb.Length ? pb[i] : 0;
            if (av != bv) return av.CompareTo(bv);
        }
        return 0;
    }

    private void FilterVersionGroups() => BuildVersionGroups();

    private async Task InitializeLoadersAsync()
    {
        await _modLoaderService.InitializeDatabaseAsync();
        // Apply the loader-support game-version filter as soon as the DB is warm,
        // so an already-selected loader filters the list without extra clicks.
        await RefreshLoaderGameFilterAsync();
    }

    // Monotonic id: only the most recent builds request may touch the UI.
    private int _buildsRequestId;

    private async Task UpdateLoaderBuildsAsync()
    {
        var requestId = ++_buildsRequestId;
        var loader = SelectedLoader;
        var version = SelectedVersion;
        if (string.IsNullOrWhiteSpace(loader) || loader == "Vanilla")
        {
            AvailableLoaderBuilds.Clear();
            SelectedLoaderBuild = "";
            OnPropertyChanged(nameof(SelectedLoaderBuild));
            LoaderErrorVisible = false;
            LoaderError = "";
            IsLoadingLoaders = false;
            return;
        }
        IsLoadingLoaders = true;
        AvailableLoaderBuilds.Clear();
        SelectedLoaderBuild = "";
        OnPropertyChanged(nameof(CanCreate));
        List<string> builds;
        try
        {
            builds = await (LoaderBuildsProviderOverride ?? _modLoaderService.GetLoaderBuildsAsync)(version, loader).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to load {loader} builds for {version}", ex);
            builds = new List<string> { "Latest (Auto)" };
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (requestId != _buildsRequestId) return; // stale response - a newer request owns the UI
            AvailableLoaderBuilds.Clear();
            foreach (var b in builds) AvailableLoaderBuilds.Add(b);
            SelectedLoaderBuild = AvailableLoaderBuilds.FirstOrDefault() ?? "";
            OnPropertyChanged(nameof(SelectedLoaderBuild));
            LoaderErrorVisible = false;
            LoaderError = "";
            IsLoadingLoaders = false;
        });
    }

    [RelayCommand]
    private void SelectLoader(string loader)
    {
        if (!string.IsNullOrWhiteSpace(loader))
            SelectedLoader = loader;
    }

    [RelayCommand]
    private void SelectVersion(string version)
    {
        if (!string.IsNullOrWhiteSpace(version))
            SelectedVersion = version;
    }

    [RelayCommand]
    private void ToggleVersionGroup(VersionGroup group)
    {
        if (group != null) group.IsExpanded = !group.IsExpanded;
    }

    // Toggle no longer used - loader builds shown automatically for non-Vanilla
    [RelayCommand]
    private void ToggleLoaderBuilds() { }
}
