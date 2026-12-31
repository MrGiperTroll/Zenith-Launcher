namespace ZenithLauncher.Models;

public class LauncherConfigData : System.Text.Json.Serialization.IJsonOnDeserialized
{
    public string JvmArgs { get; set; } = string.Empty;
    public int MinRamMb { get; set; } = 512;
    public int RamMb { get; set; } = 4096;
    public int GameWidth { get; set; } = 1280;
    public int GameHeight { get; set; } = 720;
    public bool IsFullscreen { get; set; } = false;
    public string LaunchBehavior { get; set; } = "KeepOpen";
    public string SelectedDirectoryMode { get; set; } = "Separate directory for each instance";
    public string JavaMode { get; set; } = "Recommended";
    public string CustomJavaPath { get; set; } = string.Empty;
    public string Java25Path { get; set; } = string.Empty;
    public string Java21Path { get; set; } = string.Empty;
    public string Java17Path { get; set; } = string.Empty;
    public string Java16Path { get; set; } = string.Empty;
    public string Java11Path { get; set; } = string.Empty;
    public string Java8Path { get; set; } = string.Empty;
    public string AccentColor { get; set; } = "";
    public string SimpleAccentColor { get; set; } = string.Empty;
    public string BgColor { get; set; } = "#131416";
    public string SurfaceColor { get; set; } = "#18191C";
    public string PanelColor { get; set; } = "#181A1E";
    public string SidebarBgColor { get; set; } = "#101113";
    public string CardColor { get; set; } = "#18191C";
    public string TextPrimaryColor { get; set; } = "#FFFFFF";
    public string TextSecondaryColor { get; set; } = "#8E929B";
    public string BorderDarkColor { get; set; } = "#202227";
    public string FieldColor { get; set; } = "#1B1C20";
    public string HoverColor { get; set; } = "#222429";
    public string LauncherName { get; set; } = "Zenith Launcher";
    public bool UseFlatVersionList { get; set; } = false;

    // Automatically download the required JRE (Adoptium) when no suitable local Java matches.
    public bool AutoManageJava { get; set; } = true;

    // Discord Rich Presence. Empty application id keeps the integration dormant.
    public bool DiscordRpcEnabled { get; set; }

    // UI language display name ("" = auto-detect from OS on first run).
    public string Language { get; set; } = "";
    // Comma-separated codes of optional/exotic languages added via the Add Language modal.
    public string AddedLanguages { get; set; } = string.Empty;
    // Comma-separated codes of core languages removed/hidden from the dropdown via the Add Language modal.
    public string RemovedCoreLanguages { get; set; } = string.Empty;
    public string CurseForgeApiKey { get; set; } = string.Empty;
    public bool UseDirectCurseForgeApi { get; set; } = false;

    public bool MinimizeToTrayOnClose { get; set; } = false;
    public bool HardwareAcceleration { get; set; } = true;
    public bool UiAnimationsEnabled { get; set; } = true;
    public bool UiAnimStartupEnabled { get; set; } = true;
    public bool UiAnimPageTransitionsEnabled { get; set; } = true;
    private bool _uiAnimTabsEnabled = true;
    private bool _legacyTabsSpecified;
    public bool UiAnimTabsEnabled
    {
        get => _uiAnimTabsEnabled;
        set { _uiAnimTabsEnabled = value; _legacyTabsSpecified = true; }
    }
    public bool? UiAnimCatalogEnabled { get; set; }
    private bool? _uiAnimDetailEffectsEnabled;
    private bool _detailEffectsSpecified;
    public bool? UiAnimDetailEffectsEnabled
    {
        get => _uiAnimDetailEffectsEnabled;
        set { _uiAnimDetailEffectsEnabled = value; _detailEffectsSpecified = true; }
    }
    public MotionTuning? MotionTuning { get; set; } = global::ZenithLauncher.Models.MotionTuning.Default;
    public bool UiAnimModalsEnabled { get; set; } = true;
    public bool UiAnimSidebarsEnabled { get; set; } = true;
    private bool _uiAnimPopupsEnabled;
    private bool _legacyPopupsSpecified;
    public bool UiAnimPopupsEnabled
    {
        get => _uiAnimPopupsEnabled;
        set { _uiAnimPopupsEnabled = value; _legacyPopupsSpecified = true; }
    }
    private bool? _uiAnimDropdownsEnabled;
    private bool _dropdownsSpecified;
    public bool? UiAnimDropdownsEnabled
    {
        get => _uiAnimDropdownsEnabled;
        set { _uiAnimDropdownsEnabled = value; _dropdownsSpecified = true; }
    }

    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        // The original broad tabs toggle also controlled expanders and chevrons.
        // Honor explicitly saved legacy selections; newly-created configs are restrained.
        UiAnimCatalogEnabled ??= UiAnimPageTransitionsEnabled;
        UiAnimDropdownsEnabled ??= _dropdownsSpecified || !_legacyPopupsSpecified || UiAnimPopupsEnabled;
        UiAnimDetailEffectsEnabled ??= !_detailEffectsSpecified && _legacyTabsSpecified && UiAnimTabsEnabled;
        MotionTuning = global::ZenithLauncher.Models.MotionTuning.Normalize(MotionTuning);
    }
    public bool SmoothScrollEnabled { get; set; } = true;

    public string ParticleType { get; set; } = "Off";
    public string ParticleLeafPalette { get; set; } = "Autumn";
    public string ParticleCustomImagePath { get; set; } = string.Empty;
    public int ParticleCount { get; set; } = 45;
    public double ParticleSpeed { get; set; } = 1.0;
    public double ParticleWind { get; set; } = 0.25;
    public double ParticleSize { get; set; } = 1.0;
    public double ParticleOpacity { get; set; } = 0.65;
    public bool SnowPhysicsEnabled { get; set; } = false;
    public bool WeatherSnowEnabled { get; set; } = true;
    public bool WeatherLeavesEnabled { get; set; } = true;
    public bool WeatherSakuraEnabled { get; set; } = true;
    public bool SnowBottomAccumulationEnabled { get; set; } = false;
    public bool SnowCursorInteractionEnabled { get; set; } = true;
    public bool SnowCursorWakeEnabled { get; set; } = true;
    public bool SnowHoverPopEnabled { get; set; } = true;
    public bool SnowPersistenceEnabled { get; set; } = true;
    public double SnowAccumulationRate { get; set; } = 1.0;
    public double SnowMaxHeight { get; set; } = 24.0;
    public bool IsLockAspectRatio { get; set; } = false;
    public bool ShowReleases { get; set; } = true;
    public bool ShowSnapshots { get; set; } = false;
    public bool ShowBetas { get; set; } = false;
    public bool ShowAlphas { get; set; } = false;

    public double LauncherScale { get; set; } = 1.0;
    public bool IsSidebarExpanded { get; set; } = false;

    public string ThemeSubTab { get; set; } = "Simple";
    public string ThemeMode { get; set; } = "Dark";
    public bool MaterialYouEnabled { get; set; } = false;
    public string SelectedThemeCardId { get; set; } = "zenith";
    public bool IsCustomTheme { get; set; } = false;
    public string CustomAccentColor { get; set; } = string.Empty;
    public string FontStyle { get; set; } = "Sans";
    public string CustomFontPath { get; set; } = string.Empty;

    public bool IsSetupCompleted { get; set; }

    private const string SecretPrefix = "dpapi:";
    private static readonly byte[] SecretEntropy = System.Text.Encoding.UTF8.GetBytes("ZenithLauncher_Config_v1");

    private static readonly System.StringComparison PathComparison =
        System.OperatingSystem.IsWindows() ? System.StringComparison.OrdinalIgnoreCase : System.StringComparison.Ordinal;

    private static LauncherConfigData? _cached;
    private static string? _cachedPath;
    private static System.DateTime _cachedWriteUtc;
    private static readonly object CacheGate = new();

    internal LauncherConfigData ShallowClone() => (LauncherConfigData)MemberwiseClone();

    internal static string ProtectSecret(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (value.StartsWith(SecretPrefix, System.StringComparison.Ordinal))
            return value;
        if (!System.OperatingSystem.IsWindows())
            return value;

        try
        {
            var plaintext = System.Text.Encoding.UTF8.GetBytes(value);
            var encrypted = System.Security.Cryptography.ProtectedData.Protect(
                plaintext, SecretEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return SecretPrefix + System.Convert.ToBase64String(encrypted);
        }
        catch (System.Exception ex)
        {
            ZenithLauncher.Services.LauncherLog.Error("[Config] DPAPI encryption failed for config secret.", ex);
            throw new System.InvalidOperationException("Failed to encrypt config secret securely.", ex);
        }
    }

    internal static string UnprotectSecret(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (!value.StartsWith(SecretPrefix, System.StringComparison.Ordinal))
            return value; // Legacy plaintext value; encrypted on next save.
        if (!System.OperatingSystem.IsWindows())
            return string.Empty;

        try
        {
            var encrypted = System.Convert.FromBase64String(value[SecretPrefix.Length..]);
            var decrypted = System.Security.Cryptography.ProtectedData.Unprotect(
                encrypted, SecretEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return System.Text.Encoding.UTF8.GetString(decrypted);
        }
        catch (System.Exception ex)
        {
            ZenithLauncher.Services.LauncherLog.Warn($"[Config] Failed to decrypt protected config secret: {ex.Message}");
            return string.Empty;
        }
    }

    public static void ResetCacheForTests()
    {
        lock (CacheGate)
        {
            _cached = null;
            _cachedPath = null;
            _cachedWriteUtc = default;
        }
    }

    public static void UpdateCache(LauncherConfigData config) =>
        UpdateCache(config, ZenithLauncher.Services.ZenithPaths.ConfigFilePath);

    internal static void UpdateCache(LauncherConfigData config, string path)
    {
        try
        {
            var writeUtc = System.IO.File.Exists(path) ? System.IO.File.GetLastWriteTimeUtc(path) : System.DateTime.UtcNow;
            var snapshot = (LauncherConfigData)config.MemberwiseClone();
            lock (CacheGate)
            {
                _cached = snapshot;
                _cachedPath = path;
                _cachedWriteUtc = writeUtc;
            }
        }
        catch (System.Exception ex)
        {
            ZenithLauncher.Services.LauncherLog.Warn($"[Config] Could not update config cache for '{path}': {ex.Message}");
        }
    }

    public static LauncherConfigData Load()
    {
        try
        {
            var path = ZenithLauncher.Services.ZenithPaths.ConfigFilePath;
            if (System.IO.File.Exists(path))
            {
                var writeUtc = System.IO.File.GetLastWriteTimeUtc(path);
                lock (CacheGate)
                {
                    if (_cached != null && string.Equals(_cachedPath, path, PathComparison) && _cachedWriteUtc == writeUtc)
                        return (LauncherConfigData)_cached.MemberwiseClone();
                }

                var json = System.IO.File.ReadAllText(path);
                var parsed = System.Text.Json.JsonSerializer.Deserialize(json, LauncherJsonContext.Default.LauncherConfigData) ?? new LauncherConfigData();
                parsed.CurseForgeApiKey = UnprotectSecret(parsed.CurseForgeApiKey);
                lock (CacheGate)
                {
                    _cached = (LauncherConfigData)parsed.MemberwiseClone();
                    _cachedPath = path;
                    _cachedWriteUtc = writeUtc;
                }
                return parsed;
            }
        }
        catch (System.Exception ex)
        {
            ZenithLauncher.Services.LauncherLog.Error("[Config] Failed to load launcher_config.json, falling back to defaults.", ex);
        }
        return new LauncherConfigData();
    }

    internal static LauncherConfigData? CachedCopy(string path)
    {
        var writeUtc = System.IO.File.GetLastWriteTimeUtc(path);
        lock (CacheGate)
            return string.Equals(_cachedPath, path, PathComparison) && _cachedWriteUtc == writeUtc
                ? (LauncherConfigData?)_cached?.MemberwiseClone() : null;
    }
}
