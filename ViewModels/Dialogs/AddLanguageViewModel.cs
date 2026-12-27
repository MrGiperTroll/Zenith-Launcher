using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Localization;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.ViewModels.Dialogs;

public sealed partial class ExtraLanguageItem : ObservableObject
{
    public string Code { get; init; } = string.Empty;
    public string NativeName { get; init; } = string.Empty;
    public string EnglishName { get; init; } = string.Empty;
    public string SampleChars { get; init; } = string.Empty;

    [ObservableProperty] private bool _isSupportedByFont = true;
    [ObservableProperty] private bool _isAdded;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _displayTitle = string.Empty;
    [ObservableProperty] private string _activeLabel = string.Empty;
    [ObservableProperty] private string _unsupportedText = string.Empty;
    [ObservableProperty] private string _removeText = string.Empty;

    public bool ShowEnglishName => !string.Equals(DisplayTitle, EnglishName, StringComparison.OrdinalIgnoreCase);
    public bool IsSelectEnabled => IsSupportedByFont && !IsActive;
    public bool ShowRemoveButton => IsAdded;
}

public sealed partial class AddLanguageViewModel : ObservableObject, IDisposable
{
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _activeFontName = "Segoe UI";
    [ObservableProperty] private bool _hasNoMatches;

    public ObservableCollection<ExtraLanguageItem> FilteredLanguages { get; } = new();

    public Action<string>? LanguageSelected { get; set; }
    public Action? LanguagesListChanged { get; set; }
    public Action<string>? ShowToast { get; set; }

    private bool _subscribed;

    public void Open()
    {
        EnsureSubscribed();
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
    public void AddOrUseLanguage(ExtraLanguageItem? item)
    {
        if (item == null || !item.IsSupportedByFont || item.IsActive)
            return;

        var added = L10n.AddExtraLanguage(item.Code);
        LanguagesListChanged?.Invoke();
        LanguageSelected?.Invoke(item.NativeName);
        if (added)
            ShowToast?.Invoke(string.Format(L10n.T("lang_added_toast"), item.EnglishName));
        RefreshItems();
    }

    [RelayCommand]
    public void RemoveLanguage(ExtraLanguageItem? item)
    {
        if (item == null || !item.IsAdded)
            return;

        var wasActive = string.Equals(L10n.CurrentLanguage, item.Code, StringComparison.OrdinalIgnoreCase);
        if (!L10n.RemoveExtraLanguage(item.Code))
            return;

        LanguagesListChanged?.Invoke();
        if (wasActive)
            LanguageSelected?.Invoke("English");
        ShowToast?.Invoke(string.Format(L10n.T("lang_removed_toast"), item.EnglishName));
        RefreshItems();
    }

    public void RefreshItems()
    {
        ActiveFontName = FontSupportChecker.GetActiveFontDisplayName();
        var query = (SearchQuery ?? string.Empty).Trim();
        var currentCode = L10n.CurrentLanguage;

        var matches = ExtraLanguages.All
            .Where(def => string.IsNullOrEmpty(query) ||
                          def.NativeName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.EnglishName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          def.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(def =>
            {
                var check = FontSupportChecker.CheckSupport(def.SampleChars);
                var nativeSupported = check.IsSupported && FontSupportChecker.IsSupportedByActiveFont(def.NativeName);
                var isAdded = L10n.IsExtraLanguageAdded(def.Code);
                var isActive = string.Equals(currentCode, def.Code, StringComparison.OrdinalIgnoreCase);
                return new ExtraLanguageItem
                {
                    Code = def.Code,
                    NativeName = def.NativeName,
                    EnglishName = def.EnglishName,
                    SampleChars = def.SampleChars,
                    // Fall back to EnglishName when the active font lacks glyphs for NativeName so tofu boxes never appear.
                    DisplayTitle = nativeSupported ? def.NativeName : def.EnglishName,
                    IsSupportedByFont = check.IsSupported,
                    IsAdded = isAdded,
                    IsActive = isActive,
                    ActiveLabel = L10n.T("lang_btn_active"),
                    UnsupportedText = L10n.T("lang_font_unsupported"),
                    RemoveText = L10n.T("lang_btn_remove"),
                };
            })
            .OrderByDescending(i => i.IsSupportedByFont)
            .ThenByDescending(i => i.IsActive)
            .ThenByDescending(i => i.IsAdded)
            .ToList();

        FilteredLanguages.Clear();
        foreach (var item in matches)
            FilteredLanguages.Add(item);

        HasNoMatches = FilteredLanguages.Count == 0;
    }

    private void OnFontChanged() => RefreshItems();
    private void OnLanguageChanged() => RefreshItems();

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
