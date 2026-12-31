using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels.Common;

namespace ZenithLauncher.ViewModels.Items;

public partial class ModrinthProjectItemViewModel : ViewModelBase, IDisposable
{
    public Models.ContentSource Source { get; init; } = Models.ContentSource.Modrinth;
    public Models.CatalogOrigin? Origin { get; init; }
    public bool IsCustomSource => Origin != null;
    public string ProviderName => Origin?.DisplayName ?? "";
    public bool IsCurseForge => Source == Models.ContentSource.CurseForge;
    public bool IsModrinth => Source == Models.ContentSource.Modrinth;

    public string ProjectId { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public long Downloads { get; init; }
    public long Follows { get; init; }
    public bool ShowLikes => Source != Models.ContentSource.CurseForge && Follows > 0;
    public string IconUrl { get; init; } = "";
    public string[] GameVersions { get; init; } = Array.Empty<string>();

    /// <summary>GameVersions sorted newest→oldest for the Compatibility sidebar.</summary>
    public IReadOnlyList<string> SortedGameVersions =>
        GameVersions.OrderByDescending(v => ParseVersion(v)).ToList();

    private static double ParseVersion(string v)
    {
        var digits = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray());
        var parts = digits.Split('.', StringSplitOptions.RemoveEmptyEntries);
        double result = 0;
        foreach (var p in parts)
        {
            if (int.TryParse(p, out var n))
                result = result * 1000 + n;
        }
        return result;
    }

    public string[] Categories { get; init; } = Array.Empty<string>();
        private readonly string[] _loaders = Array.Empty<string>();
    public string[] Loaders
    {
        get => _loaders;
        init => _loaders = value?.Select(Models.ModrinthFullProject.FormatPlatformName).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray() ?? Array.Empty<string>();
    }
    public DateTime Created { get; init; }
    public DateTime Updated { get; init; }
    public string ProjectType { get; init; } = "mod";

    public string ProjectTypeDisplay
    {
        get
        {
            var type = (ProjectType ?? "").Trim().ToLowerInvariant();
            return type switch
            {
                "mod" => L10n.T("ptype_mod"),
                "modpack" => L10n.T("ptype_modpack"),
                "resourcepack" => L10n.T("ptype_resourcepack"),
                "shader" => L10n.T("ptype_shader"),
                "datapack" => L10n.T("ptype_datapack"),
                "plugin" => L10n.T("ptype_plugin"),
                _ => type.Length == 0 ? L10n.T("ptype_mod") : char.ToUpperInvariant(type[0]) + type[1..]
            };
        }
    }

    public string GameVersionsLabel =>
        GameVersions.Length > 0 ? string.Join(", ", GameVersions) : "";

    public string LoadersLabel =>
        Loaders.Length > 0 ? string.Join(", ", Loaders) : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon), nameof(ShowMissingIcon))]
    private Bitmap? _icon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissingIcon))]
    private bool _isIconLoading;

    private int _iconLoadGeneration;
    public bool ShowMissingIcon => !HasIcon && !IsIconLoading;

    internal int BeginIconLoad()
    {
        IsIconLoading = !HasIcon;
        return ++_iconLoadGeneration;
    }

    internal void CompleteIconLoad(int generation, byte[]? bytes)
        => SetIconCore(bytes, generation);

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    private bool _isInstalled;

    [ObservableProperty]
    private string _installedVersion = "";
    [ObservableProperty] private string _installedGameVersion = "";

    [ObservableProperty]
    private bool _isHovered;

    public bool HasIcon => Icon != null;

    public string ProjectUrl =>
        Origin != null ? Origin.ProjectUrl :
        !string.IsNullOrWhiteSpace(Slug)
            ? $"https://modrinth.com/{(string.IsNullOrWhiteSpace(ProjectType) ? "mod" : ProjectType.Trim())}/{Uri.EscapeDataString(Slug)}"
            : "";

    public string DownloadsLabel
    {
        get
        {
            var count = Downloads >= 1_000_000_000 ? $"{Downloads / 1e9:0.##}B"
                      : Downloads >= 1_000_000 ? $"{Downloads / 1e6:0.##}M"
                      : Downloads >= 1_000 ? $"{Downloads / 1e3:0.#}K"
                      : $"{Downloads}";
            return string.Format(L10n.T("mp_downloads_count"), count);
        }
    }

    public string VersionsLabel =>
        GameVersions.Length > 0
            ? $"MC {GameVersions[0]}{(GameVersions.Length > 1 ? $" +{GameVersions.Length - 1}" : "")}"
            : "";

    public string FormattedDate => Updated == default ? "" : Updated.ToString("dd.MM.yyyy");

    public string FollowsLabel =>
        Follows >= 1_000_000 ? $"{Follows / 1e6:0.#}M"
        : Follows >= 1_000 ? $"{Follows / 1e3:0.#}K"
        : $"{Follows}";

    public string RelativeUpdated
    {
        get
        {
            if (Updated == default) return "";
            var span = DateTime.UtcNow - Updated;
            if (span.TotalHours < 1) return string.Format(L10n.T("time_ago_minutes"), Math.Max(1, (int)span.TotalMinutes));
            if (span.TotalDays < 1) return string.Format(L10n.T("time_ago_hours"), (int)span.TotalHours);
            if (span.TotalDays < 30) return string.Format(L10n.T("time_ago_days"), (int)span.TotalDays);
            if (span.TotalDays < 365) return string.Format(L10n.T("time_ago_months"), (int)(span.TotalDays / 30));
            return string.Format(L10n.T("time_ago_years"), (int)(span.TotalDays / 365));
        }
    }

    public IReadOnlyList<string> DisplayTags
    {
        get
        {
            var list = new List<string>();
            foreach (var l in Loaders)
            {
                if (!string.IsNullOrWhiteSpace(l)) list.Add(l);
            }
            foreach (var c in Categories)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                if (c.Equals("fabric", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("forge", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("quilt", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("neoforge", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("neoforged", StringComparison.OrdinalIgnoreCase)) continue;
                var formatted = char.ToUpperInvariant(c[0]) + c[1..].Replace('-', ' ');
                list.Add(formatted);
                if (list.Count >= 5) break;
            }
            return list;
        }
    }

    public string TagsLabel
    {
        get
        {
            var tags = new System.Collections.Generic.List<string>();
            if (Loaders.Length > 0) tags.AddRange(Loaders);
            foreach (var c in Categories)
            {
                if (c.Equals("fabric", System.StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("forge", System.StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("quilt", System.StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("neoforged", System.StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("fabric", System.StringComparison.OrdinalIgnoreCase)) continue;
                tags.Add(c);
                if (tags.Count >= 4) break;
            }
            return tags.Count == 0 ? "" : string.Join(" • ", tags);
        }
    }

    internal void RefreshLanguage()
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(InstallButtonText));
        OnPropertyChanged(nameof(RelativeUpdated));
        OnPropertyChanged(nameof(DownloadsLabel));
        OnPropertyChanged(nameof(ProjectTypeDisplay));
    }

    private Services.Catalog.PackTransfer? _interruptedPack;
    internal Services.Catalog.PackTransfer? InterruptedPack
    {
        get => _interruptedPack;
        set { _interruptedPack = value; OnPropertyChanged(nameof(InstallButtonText)); }
    }

    public string InstallButtonText =>
        IsInstalling
            ? (IsHovered ? L10n.T("btn_cancel") : L10n.T("mi_installing"))
            : InterruptedPack != null ? L10n.T("pack_manual_continue")
            : IsInstalled
                ? (IsHovered ? L10n.T("mi_delete") : L10n.T("mi_installed"))
                : (ProjectType == "modpack" ? L10n.T("mi_install") : L10n.T("mi_add_to_instance"));

    partial void OnIsInstallingChanged(bool value) => OnPropertyChanged(nameof(InstallButtonText));
    partial void OnIsInstalledChanged(bool value) => OnPropertyChanged(nameof(InstallButtonText));
    partial void OnIsHoveredChanged(bool value) => OnPropertyChanged(nameof(InstallButtonText));

    private volatile bool _disposed;

    public void SetIcon(byte[]? bytes) => SetIconCore(bytes, null);

    private void SetIconCore(byte[]? bytes, int? generation)
    {
        if (_disposed) return;
        bool IsCurrent() => !_disposed && (!generation.HasValue || generation.Value == _iconLoadGeneration);
        void Finish()
        {
            if (IsCurrent()) IsIconLoading = false;
        }
        if (bytes is not { Length: > 0 })
        {
            if (Dispatcher.UIThread.CheckAccess()) Finish();
            else Dispatcher.UIThread.Post(Finish);
            return;
        }
        Task.Run(() =>
        {
            try
            {
                if (_disposed) return;
                using var ms = new MemoryStream(bytes);
                var bmp = Bitmap.DecodeToWidth(ms, 72, BitmapInterpolationMode.MediumQuality);
                if (_disposed)
                {
                    try { bmp.Dispose(); } catch { }
                    return;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsCurrent())
                    {
                        try { bmp.Dispose(); } catch { }
                        return;
                    }
                    var old = Icon;
                    Icon = bmp;
                    try { old?.Dispose(); } catch { }
                    Finish();
                });
            }
            catch { Dispatcher.UIThread.Post(Finish); }
        });
    }
    public void Dispose()
    {
        _disposed = true;
        try { Icon?.Dispose(); } catch { }
        Icon = null;
        IsIconLoading = false;
        GC.SuppressFinalize(this);
    }
}
