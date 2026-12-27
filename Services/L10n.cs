using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ZenithLauncher.Services.Localization;
using ZenithLauncher.Services.Localization.Locales;

namespace ZenithLauncher.Services;

/// <summary>
/// Lightweight UI localization engine.
///
/// XAML usage:   Text="{l10n:Tr set_memory}"
/// Code usage:   L10n.T("crash_generic_title")
///
/// The engine exposes a string indexer; every live binding re-reads its value
/// when the language changes (PropertyChanged(null) refreshes all bindings).
/// Missing keys fall back to English and finally to the key itself, so new UI
/// is never blank while translations catch up.
/// </summary>
public sealed class L10n : System.ComponentModel.INotifyPropertyChanged
{
    public static L10n Instance { get; } = new();

    private static readonly (string Code, string DisplayName)[] CoreLanguageEntries =
    [
        ("en", "English"),
        ("uk", "Українська"),
        ("ru", "Русский"),
        ("tr", "Türkçe"),
        ("de", "Deutsch"),
        ("fr", "Français"),
        ("es", "Español"),
        ("pt-BR", "Português (Brasil)"),
        ("pl", "Polski"),
    ];

    /// <summary>Core bundled languages with full key parity.</summary>
    public static readonly string[] CoreLanguageDisplayNames =
    {
        "Auto", "English", "Українська", "Русский", "Türkçe", "Deutsch", "Français",
        "Español", "Português (Brasil)", "Polski",
    };

    private static readonly List<string> AddedExtraCodes = new();
    private static readonly List<string> RemovedCoreCodes = new();

    /// <summary>Display names shown in the settings language selector (Auto + installed core + added extras).</summary>
    public static string[] LanguageDisplayNames
    {
        get
        {
            var list = new List<string>(1 + CoreLanguageEntries.Length + AddedExtraCodes.Count) { "Auto" };
            foreach (var (code, displayName) in CoreLanguageEntries)
            {
                if (!IsCoreLanguageRemoved(code))
                    list.Add(displayName);
            }
            foreach (var code in AddedExtraCodes)
            {
                var def = ExtraLanguages.FindByCode(code);
                if (def != null && !list.Contains(def.NativeName))
                    list.Add(def.NativeName);
            }
            return list.ToArray();
        }
    }

    public static IReadOnlyList<string> GetAddedExtraCodes() => AddedExtraCodes.ToArray();

    public static string SerializeAddedExtraCodes() => string.Join(",", AddedExtraCodes);

    public static string SerializeRemovedCoreCodes() => string.Join(",", RemovedCoreCodes);

    public static bool IsCoreLanguage(string code) =>
        CoreLanguageEntries.Any(e => string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsCoreLanguageRemoved(string code) =>
        RemovedCoreCodes.Any(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsExtraLanguageAdded(string code) =>
        AddedExtraCodes.Any(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsLanguageInstalled(string code) =>
        IsCoreLanguage(code) ? !IsCoreLanguageRemoved(code) : IsExtraLanguageAdded(code);

    public static void SetRemovedCoreLanguages(string? serialized)
    {
        RemovedCoreCodes.Clear();
        if (string.IsNullOrWhiteSpace(serialized))
            return;

        foreach (var part in serialized.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var entry = CoreLanguageEntries.FirstOrDefault(e => string.Equals(e.Code, part, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Code) && !IsCoreLanguageRemoved(entry.Code))
                RemovedCoreCodes.Add(entry.Code);
        }
    }

    public static bool AddLanguage(string code)
    {
        if (IsCoreLanguage(code))
        {
            var idx = RemovedCoreCodes.FindIndex(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return false;
            RemovedCoreCodes.RemoveAt(idx);
            return true;
        }
        return AddExtraLanguage(code);
    }

    public static bool RemoveLanguage(string code)
    {
        if (IsCoreLanguage(code))
        {
            var entry = CoreLanguageEntries.FirstOrDefault(e => string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(entry.Code) || IsCoreLanguageRemoved(entry.Code))
                return false;
            RemovedCoreCodes.Add(entry.Code);
            return true;
        }
        return RemoveExtraLanguage(code);
    }

    public static void SetAddedExtraLanguages(string? serialized)
    {
        AddedExtraCodes.Clear();
        if (string.IsNullOrWhiteSpace(serialized))
            return;

        foreach (var part in serialized.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var def = ExtraLanguages.FindByCode(part);
            if (def != null && !IsExtraLanguageAdded(def.Code))
                AddedExtraCodes.Add(def.Code);
        }
    }

    public static bool AddExtraLanguage(string code)
    {
        var def = ExtraLanguages.FindByCode(code);
        if (def == null || IsExtraLanguageAdded(def.Code))
            return false;

        AddedExtraCodes.Add(def.Code);
        return true;
    }

    public static bool RemoveExtraLanguage(string code)
    {
        var idx = AddedExtraCodes.FindIndex(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return false;

        AddedExtraCodes.RemoveAt(idx);
        return true;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>>? _strings;

    /// <summary>Language code -> dictionary, built lazily on first access.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> Strings =>
        _strings ??= BuildStringsMap();

    private static Dictionary<string, IReadOnlyDictionary<string, string>> BuildStringsMap()
    {
        var map = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = LocaleEn.Strings,
            ["uk"] = LocaleUk.Strings,
            ["ru"] = LocaleRu.Strings,
            ["tr"] = LocaleTr.Strings,
            ["de"] = LocaleDe.Strings,
            ["fr"] = LocaleFr.Strings,
            ["es"] = LocaleEs.Strings,
            ["pt-BR"] = LocalePtBr.Strings,
            ["pl"] = LocalePl.Strings,
        };

        foreach (var extra in ExtraLanguages.All)
            map[extra.Code] = extra.Strings;

        return map;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised after the active language changed. TrExtension subscribes and
    /// re-applies every translated label in open windows.
    /// </summary>
    public static event Action? LanguageChanged;

    private static string _currentCode = DetectSystemCode();
    public static string CurrentLanguage => _currentCode;

    /// <summary>
    /// Translate a key in the current language. Never returns null or empty:
    /// falls back current dictionary -> English -> the key itself.
    /// </summary>
    public static string T(string key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            if (TranslationEditorService.IsEnabled &&
                TranslationEditorService.TryGetOverride(_currentCode, key, out var overridden))
                return overridden;

            var strings = Strings;
            if (strings.TryGetValue(_currentCode, out var dict) && dict != null &&
                dict.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
                return value;

            if (LocaleEn.Strings.TryGetValue(key, out var enValue) && !string.IsNullOrEmpty(enValue))
                return enValue;
        }
        return key ?? string.Empty;
    }

    internal static string GetEnglishValue(string key) =>
        !string.IsNullOrEmpty(key) && LocaleEn.Strings.TryGetValue(key, out var val) ? val : key ?? string.Empty;

    internal static string? TryFindKeyByText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (Strings.TryGetValue(_currentCode, out var dict) && dict != null)
        {
            foreach (var kvp in dict)
            {
                var effective = TranslationEditorService.IsEnabled &&
                                TranslationEditorService.TryGetOverride(_currentCode, kvp.Key, out var ov)
                    ? ov
                    : kvp.Value;
                if (string.Equals(effective, text, StringComparison.Ordinal))
                    return kvp.Key;
            }
        }

        foreach (var kvp in LocaleEn.Strings)
        {
            var effective = TranslationEditorService.IsEnabled &&
                            TranslationEditorService.TryGetOverride(_currentCode, kvp.Key, out var ov)
                ? ov
                : kvp.Value;
            if (string.Equals(effective, text, StringComparison.Ordinal))
                return kvp.Key;
        }

        return null;
    }

    internal static void NotifyLanguageRefreshed()
    {
        if (LanguageChanged is { } listeners)
        {
            foreach (Action refresh in listeners.GetInvocationList())
            {
                try { refresh(); }
                catch (Exception ex) { LauncherLog.Error("Language refresh failed", ex); }
            }
        }
        Instance.PropertyChanged?.Invoke(Instance, new System.ComponentModel.PropertyChangedEventArgs(null));
    }

    /// <summary>Avalonia indexer binding source.</summary>
    public string this[string key] => T(key);

    /// <summary>Apply language by display name or code ("Auto" detects from OS).</summary>
    public static void ApplyDisplay(string? displayName)
    {
        var trimmed = (displayName ?? "").Trim();
        string code = trimmed switch
        {
            "English" or "en" => "en",
            "Українська" or "uk" => "uk",
            "Русский" or "ru" => "ru",
            "Türkçe" or "tr" => "tr",
            "Deutsch" or "de" => "de",
            "Français" or "fr" => "fr",
            "Español" or "es" => "es",
            "Português (Brasil)" or "pt-BR" or "pt-br" or "pt" => "pt-BR",
            "Polski" or "pl" => "pl",
            "Auto" or "auto" or "" => DetectSystemCode(),
            _ => ResolveExtraCodeOrCurrent(trimmed),
        };

        bool changed = !string.Equals(code, _currentCode, StringComparison.OrdinalIgnoreCase);
        _currentCode = code;

        // Refresh every live {l10n:Tr} label, then notify plain indexer bindings.
        NotifyLanguageRefreshed();
        if (changed)
            LauncherLog.Info($"UI language set to '{displayName}' ({code}).");
    }

    private static string ResolveExtraCodeOrCurrent(string trimmed)
    {
        var extra = ExtraLanguages.Find(trimmed);
        if (extra == null)
            return _currentCode;

        AddExtraLanguage(extra.Code);
        return extra.Code;
    }

    public static string CurrentDisplay =>
        _currentCode switch
        {
            "en" => "English",
            "uk" => "Українська",
            "ru" => "Русский",
            "tr" => "Türkçe",
            "de" => "Deutsch",
            "fr" => "Français",
            "es" => "Español",
            "pt-BR" => "Português (Brasil)",
            "pl" => "Polski",
            _ => ExtraLanguages.FindByCode(_currentCode)?.NativeName ?? "Auto",
        };

    private static string DetectSystemCode()
    {
        try
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant() switch
            {
                "uk" => "uk",
                "ru" => "ru",
                "tr" => "tr",
                "de" => "de",
                "fr" => "fr",
                "es" => "es",
                "pt" => "pt-BR",
                "pl" => "pl",
                _ => "en",
            };
        }
        catch { return "en"; }
    }
}
