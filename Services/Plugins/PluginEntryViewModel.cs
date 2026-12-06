using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ZenithLauncher.Services.Plugins;

public partial class PluginEntryViewModel : ObservableObject
{
    public const int MaxAuditEntries = 30;

    private readonly Func<string, bool, Task> _onToggleRequested;
    private readonly Action<string> _onRemoveRequested;
    private readonly Action<string>? _onClearAuditRequested;
    private readonly Action? _onFilterStateInvalidated;
    private bool _suppressToggle;

    public PluginEntryViewModel(
        PluginManifest manifest,
        Func<string, bool, Task> onToggleRequested,
        Action<string> onRemoveRequested,
        Action<string>? onClearAuditRequested = null,
        Action? onFilterStateInvalidated = null)
    {
        _onToggleRequested = onToggleRequested;
        _onRemoveRequested = onRemoveRequested;
        _onClearAuditRequested = onClearAuditRequested;
        _onFilterStateInvalidated = onFilterStateInvalidated;
        ApplyManifest(manifest);
    }

    public string Id { get; private set; } = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _version = "1.0.0";
    [ObservableProperty] private string _author = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _sourcePath = string.Empty;
    [ObservableProperty] private string _fileHash = string.Empty;
    [ObservableProperty] private PluginRuntimeKind _runtimeKind = PluginRuntimeKind.Js;

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _needsTrust;
    [ObservableProperty] private PluginLoadStatus _status = PluginLoadStatus.Disabled;
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private Control? _customSettingsView;

    public ObservableCollection<PluginSettingItem> Settings { get; } = new();
    public ObservableCollection<PluginPermissionItem> Permissions { get; } = new();
    public ObservableCollection<PluginAuditEntry> AuditEntries { get; } = new();

    public string RuntimeKindKey => RuntimeKind == PluginRuntimeKind.Js ? "js" : "dotnet";
    public string RuntimeLabel => RuntimeKind == PluginRuntimeKind.Js ? "JS" : ".NET";
    public string RuntimeDisplayName => RuntimeKind == PluginRuntimeKind.Js ? "JavaScript (.js)" : ".NET (.dll)";
    public bool IsJsPlugin => RuntimeKind == PluginRuntimeKind.Js;
    public bool IsManagedDll => RuntimeKind == PluginRuntimeKind.ManagedDll;
    public bool HasAuthor => !string.IsNullOrWhiteSpace(Author);
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasError => !string.IsNullOrWhiteSpace(LastError);
    public bool HasSettings => Settings.Count > 0;
    public bool HasCustomSettingsView => CustomSettingsView != null;
    public bool HasDeclarativeOrCustomSettings => HasCustomSettingsView || HasSettings;
    public bool ShowNoSettingsPlaceholder => !HasCustomSettingsView && !HasSettings;
    public bool HasPermissions => Permissions.Count > 0;
    public bool ShowPermissionsSectionTab => IsJsPlugin;
    public bool ShowNoJsPermissionsPlaceholder => IsJsPlugin && !HasPermissions;
    public bool HasAuditEntries => AuditEntries.Count > 0;
    public int AuditCount => AuditEntries.Count;
    public bool CanExpandSettings => HasDeclarativeOrCustomSettings || HasError;
    public bool IsErrorStatus => Status == PluginLoadStatus.Error;
    public bool IsLoadedStatus => Status == PluginLoadStatus.Loaded;

    public string VersionAndAuthorDisplay =>
        HasAuthor ? $"{Version} · {Author}" : Version;

    public string StatusText => Status switch
    {
        PluginLoadStatus.Loaded => L10n.T("plugins_status_loaded"),
        PluginLoadStatus.NeedsTrustConfirmation => L10n.T("plugins_status_untrusted"),
        PluginLoadStatus.Error => L10n.T("plugins_status_error"),
        _ => L10n.T("plugins_status_disabled")
    };

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(HasAuthor));
    partial void OnVersionChanged(string value) => OnPropertyChanged(nameof(VersionAndAuthorDisplay));
    partial void OnAuthorChanged(string value)
    {
        OnPropertyChanged(nameof(HasAuthor));
        OnPropertyChanged(nameof(VersionAndAuthorDisplay));
    }
    partial void OnDescriptionChanged(string value) => OnPropertyChanged(nameof(HasDescription));
    partial void OnLastErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanExpandSettings));
        if (!CanExpandSettings && IsExpanded)
            IsExpanded = false;
    }
    partial void OnCustomSettingsViewChanged(Control? value)
    {
        OnPropertyChanged(nameof(HasCustomSettingsView));
        OnPropertyChanged(nameof(HasDeclarativeOrCustomSettings));
        OnPropertyChanged(nameof(ShowNoSettingsPlaceholder));
        OnPropertyChanged(nameof(CanExpandSettings));
        if (!CanExpandSettings && IsExpanded)
            IsExpanded = false;
    }

    partial void OnStatusChanged(PluginLoadStatus value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanExpandSettings));
        OnPropertyChanged(nameof(IsErrorStatus));
        OnPropertyChanged(nameof(IsLoadedStatus));
    }

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CanExpandSettings));
        _onFilterStateInvalidated?.Invoke();

        if (!_suppressToggle)
            _ = _onToggleRequested(Id, value);
    }

    public bool MatchesFilter(string? query, string filterMode)
    {
        var matchesMode = filterMode switch
        {
            "Enabled" => IsEnabled,
            "Js" => RuntimeKind == PluginRuntimeKind.Js,
            "DotNet" => RuntimeKind == PluginRuntimeKind.ManagedDll,
            _ => true
        };

        if (!matchesMode)
            return false;

        var q = query?.Trim();
        if (string.IsNullOrEmpty(q))
            return true;

        return Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Author.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Id.Contains(q, StringComparison.OrdinalIgnoreCase)
            || FileName.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    public void ApplyManifest(PluginManifest manifest)
    {
        Id = manifest.Id;
        Name = string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name;
        Version = string.IsNullOrWhiteSpace(manifest.Version) ? "1.0.0" : manifest.Version;
        Author = manifest.Author;
        Description = manifest.Description;
        FileName = manifest.FileName;
        SourcePath = manifest.SourcePath;
        FileHash = manifest.FileHash;
        RuntimeKind = manifest.RuntimeKind;
        OnPropertyChanged(nameof(RuntimeLabel));
        OnPropertyChanged(nameof(RuntimeDisplayName));
        OnPropertyChanged(nameof(RuntimeKindKey));
        OnPropertyChanged(nameof(IsJsPlugin));
        OnPropertyChanged(nameof(IsManagedDll));
        OnPropertyChanged(nameof(ShowPermissionsSectionTab));
        OnPropertyChanged(nameof(VersionAndAuthorDisplay));
        OnPropertyChanged(nameof(ShowNoJsPermissionsPlaceholder));
    }

    public void SetEnabledSilent(bool enabled)
    {
        if (IsEnabled == enabled)
            return;

        _suppressToggle = true;
        try
        {
            IsEnabled = enabled;
        }
        finally
        {
            _suppressToggle = false;
        }
    }

    public void SyncAuditEntries(IReadOnlyList<PluginAuditEntry> entries)
    {
        AuditEntries.Clear();
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            AuditEntries.Add(entries[i]);
        }

        OnPropertyChanged(nameof(HasAuditEntries));
        OnPropertyChanged(nameof(AuditCount));
    }

    public void AppendAuditEntry(PluginAuditEntry entry)
    {
        AuditEntries.Insert(0, entry);
        while (AuditEntries.Count > MaxAuditEntries)
            AuditEntries.RemoveAt(AuditEntries.Count - 1);

        OnPropertyChanged(nameof(HasAuditEntries));
        OnPropertyChanged(nameof(AuditCount));
    }

    public void RefreshSettingsUiState()
    {
        OnPropertyChanged(nameof(HasSettings));
        OnPropertyChanged(nameof(HasCustomSettingsView));
        OnPropertyChanged(nameof(HasDeclarativeOrCustomSettings));
        OnPropertyChanged(nameof(ShowNoSettingsPlaceholder));
        OnPropertyChanged(nameof(HasPermissions));
        OnPropertyChanged(nameof(ShowNoJsPermissionsPlaceholder));
        OnPropertyChanged(nameof(HasAuditEntries));
        OnPropertyChanged(nameof(AuditCount));
        OnPropertyChanged(nameof(CanExpandSettings));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(RuntimeDisplayName));
        if (!CanExpandSettings && IsExpanded)
            IsExpanded = false;
        foreach (var perm in Permissions)
            perm.RefreshText();
        foreach (var audit in AuditEntries)
            audit.NotifyLocalizationChanged();
    }

    [RelayCommand]
    private void ToggleExpand()
    {
        if (CanExpandSettings)
            IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    private void ClearAuditLog()
    {
        _onClearAuditRequested?.Invoke(Id);
    }

    [RelayCommand]
    private void RequestEnableWithTrust()
    {
        if (!IsEnabled)
            _ = _onToggleRequested(Id, true);
    }

    [RelayCommand]
    private void Remove() => _onRemoveRequested(Id);
}
