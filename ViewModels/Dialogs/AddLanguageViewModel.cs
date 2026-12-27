using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Localization;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.ViewModels.Dialogs;

public sealed class FontPickerOption
{
    public string StyleKey { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
}

public sealed partial class ExtraLanguageItem : ObservableObject
{
    public string Code { get; init; } = string.Empty;
    public string NativeName { get; init; } = string.Empty;
    public string EnglishName { get; init; } = string.Empty;
    public string SampleChars { get; init; } = string.Empty;
    public bool IsCore { get; init; }

    [ObservableProperty] private bool _isSupportedByFont = true;
    [ObservableProperty] private string? _suggestedFontStyle;
    [ObservableProperty] private string _suggestedFontDisplay = string.Empty;
    [ObservableProperty] private bool _isAdded;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _displayTitle = string.Empty;
    [ObservableProperty] private string _actionText = string.Empty;
    [ObservableProperty] private string _statusHint = string.Empty;
    [ObservableProperty] private string _removeText = string.Empty;

    public bool CanAutoSwitchFont => !IsSupportedByFont && !string.IsNullOrEmpty(SuggestedFontStyle);
    public bool IsAvailable => IsSupportedByFont || CanAutoSwitchFont;
    public bool ShowEnglishName => !string.Equals(DisplayTitle, EnglishName, StringComparison.OrdinalIgnoreCase);
    public bool HasStatusHint => !string.IsNullOrEmpty(StatusHint);
    public bool IsPrimaryActionEnabled => !IsActive && IsAvailable;
    public bool IsDownloadAction => !IsAdded && !IsActive;
    public bool IsUseAction => IsAdded && !IsActive;
    public bool ShowRemoveButton => IsAdded;
}

public sealed partial class AddLanguageViewModel : ObservableObject, IDisposable
{
    private readonly record struct CatalogEntry(string Code, string NativeName, string EnglishName, string SampleChars, bool IsCore);

    private static readonly CatalogEntry[] CoreCatalog =
    [
        new("en", "English", "English", "English", true),
        new("uk", "Українська", "Ukrainian", "Українськаїієґ", true),
        new("ru", "Русский", "Russian", "Русский", true),
        new("tr", "Türkçe", "Turkish", "Türkçeğşıöüçİ", true),
        new("de", "Deutsch", "German", "Deutschäöüß", true),
        new("fr", "Français", "French", "Françaiséèêç", true),
        new("es", "Español", "Spanish", "Españolñáéíóú", true),
        new("pt-BR", "Português (Brasil)", "Portuguese (Brazil)", "Portuguêsãõç", true),
        new("pl", "Polski", "Polish", "Polskiąćęłńóśźż", true),
    ];

    private static readonly string[] PresetFontStyles =
        ["Sans", "Minecraft", "Serif", "Monospace", "System Default", "Custom..."];

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _activeFontName = "Segoe UI";
    [ObservableProperty] private bool _hasNoMatches;

    public ObservableCollection<ExtraLanguageItem> FilteredLanguages { get; } = new();
    public ObservableCollection<FontPickerOption> FontOptions { get; } = new();

    public Action<string>? LanguageSelected { get; set; }
    public Action? LanguagesListChanged { get; set; }
    public Action<string>? ShowToast { get; set; }
    public Action<string>? FontStyleChangeRequested { get; set; }
    public Action? BrowseCustomFontRequested { get; set; }

    private bool _subscribed;

    public static int TotalCatalogCount => CoreCatalog.Length + ExtraLanguages.All.Count;

    public void Open()
    {
        EnsureSubscribed();
        RefreshFontOptions();
        RefreshItems();
        IsOpen = true;
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        Unsubscribe();
    }

    [RelayCommand]
    public void ClearSearch() => SearchQuery = string.Empty;

    partial void OnSearchQueryChanged(string value) => RefreshItems();

    [RelayCommand]
    public void SelectFontStyle(FontPickerOption? option)
    {
        if (option == null)
            return;

        if (string.Equals(option.StyleKey, "Custom...", StringComparison.Ordinal))
        {
            BrowseCustomFontRequested?.Invoke();
            return;
        }

        if (FontStyleChangeRequested != null)
            FontStyleChangeRequested(option.StyleKey);
        else
            ZenithTheme.ApplyFont(option.StyleKey);

        RefreshFontOptions();
        RefreshItems();
    }

    [RelayCommand]
    public void AddOrUseLanguage(ExtraLanguageItem? item)
    {
        if (item == null || !item.IsAvailable || item.IsActive)
            return;

        // First click ("Download") only registers the language in the dropdown without switching to it.
        if (!item.IsAdded)
        {
            if (L10n.AddLanguage(item.Code))
            {
                LanguagesListChanged?.Invoke();
                ShowToast?.Invoke(string.Format(L10n.T("lang_added_toast"), item.EnglishName));
            }
            RefreshItems();
            return;
        }

        // Subsequent click ("Use") activates the language and auto-switches font when needed.
        if (!item.IsSupportedByFont && !string.IsNullOrEmpty(item.SuggestedFontStyle))
        {
            if (FontStyleChangeRequested != null)
                FontStyleChangeRequested(item.SuggestedFontStyle);
            else
                ZenithTheme.ApplyFont(item.SuggestedFontStyle);
        }

        LanguageSelected?.Invoke(item.NativeName);
        RefreshFontOptions();
        RefreshItems();
    }

    [RelayCommand]
    public void RemoveLanguage(ExtraLanguageItem? item)
    {
        if (item == null || !item.IsAdded)
            return;

        var wasActive = string.Equals(L10n.CurrentLanguage, item.Code, StringComparison.OrdinalIgnoreCase);
        if (!L10n.RemoveLanguage(item.Code))
            return;

        LanguagesListChanged?.Invoke();
        if (wasActive)
        {
            var fallback = L10n.LanguageDisplayNames.FirstOrDefault(n => n != "Auto") ?? "Auto";
            LanguageSelected?.Invoke(fallback);
        }
        ShowToast?.Invoke(string.Format(L10n.T("lang_removed_toast"), item.EnglishName));
        RefreshItems();
    }

    public void RefreshFontOptions()
    {
        var currentStyle = ZenithTheme.CurrentFontStyle;
        FontOptions.Clear();
        foreach (var style in PresetFontStyles)
        {
            var label = style switch
            {
                "System Default" => L10n.T("font_system_default"),
                "Custom..." => L10n.T("font_custom"),
                _ => style,
            };
            FontOptions.Add(new FontPickerOption
            {
                StyleKey = style,
                Label = label,
                IsSelected = string.Equals(currentStyle, style, StringComparison.OrdinalIgnoreCase),
            });
        }
    }

    public void RefreshItems()
    {
        ActiveFontName = FontSupportChecker.GetActiveFontDisplayName();
        var query = (SearchQuery ?? string.Empty).Trim();
        var currentCode = L10n.CurrentLanguage;

        var catalog = CoreCatalog.Concat(
            ExtraLanguages.All.Select(d => new CatalogEntry(d.Code, d.NativeName, d.EnglishName, d.SampleChars, false)));

        var matches = catalog
            .Where(def => string.IsNullOrEmpty(query) ||
                          def.NativeName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.EnglishName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(def =>
            {
                var check = FontSupportChecker.CheckSupport(def.SampleChars);
                var nativeSupported = check.IsSupported && FontSupportChecker.IsSupportedByActiveFont(def.NativeName);
                var autoFont = check.IsSupported ? null : FontSupportChecker.FindSupportedFont(def.SampleChars, def.NativeName);
                var isAdded = L10n.IsLanguageInstalled(def.Code);
                var isActive = string.Equals(currentCode, def.Code, StringComparison.OrdinalIgnoreCase);
                var statusHint = check.IsSupported
                    ? string.Empty
                    : (autoFont is { } match ? match.DisplayName : L10n.T("lang_font_unsupported"));

                return new ExtraLanguageItem
                {
                    Code = def.Code,
                    NativeName = def.NativeName,
                    EnglishName = def.EnglishName,
                    SampleChars = def.SampleChars,
                    IsCore = def.IsCore,
                    DisplayTitle = nativeSupported ? def.NativeName : def.EnglishName,
                    IsSupportedByFont = check.IsSupported,
                    SuggestedFontStyle = autoFont?.FontStyle,
                    SuggestedFontDisplay = autoFont?.DisplayName ?? string.Empty,
                    IsAdded = isAdded,
                    IsActive = isActive,
                    ActionText = isActive
                        ? L10n.T("lang_btn_active")
                        : (isAdded ? L10n.T("lang_btn_use") : L10n.T("lang_btn_add")),
                    StatusHint = statusHint,
                    RemoveText = L10n.T("lang_btn_remove"),
                };
            })
            .ToList();

        FilteredLanguages.Clear();
        foreach (var item in matches)
            FilteredLanguages.Add(item);

        HasNoMatches = FilteredLanguages.Count == 0;
    }

    private void OnFontChanged()
    {
        RefreshFontOptions();
        RefreshItems();
    }

    private void OnLanguageChanged()
    {
        RefreshFontOptions();
        RefreshItems();
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        ZenithTheme.FontChanged += OnFontChanged;
        L10n.LanguageChanged += OnLanguageChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        ZenithTheme.FontChanged -= OnFontChanged;
        L10n.LanguageChanged -= OnLanguageChanged;
    }

    public void Dispose() => Unsubscribe();
}
