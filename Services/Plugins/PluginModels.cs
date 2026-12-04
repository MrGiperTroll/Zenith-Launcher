using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

public enum PluginRuntimeKind
{
    Js,
    ManagedDll
}

public enum PluginLoadStatus
{
    Disabled,
    Loaded,
    NeedsTrustConfirmation,
    Error
}

public enum PluginAuditOutcome
{
    Allowed,
    Denied,
    Filtered,
    Error
}

public static class PluginPermissions
{
    public const string FsInstances = "fs.instances";
    public const string FsFull = "fs.full";
    public const string Network = "network";
    public const string JvmAdvanced = "jvm.advanced";
    public const string AccountsManage = "accounts.manage";

    public static readonly IReadOnlyList<string> AllElevated =
    [
        FsInstances,
        FsFull,
        Network,
        JvmAdvanced,
        AccountsManage
    ];

    public static List<string> Normalize(IEnumerable<string>? rawPermissions)
    {
        var result = new List<string>();
        if (rawPermissions == null)
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawPermissions)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var normalized = raw.Trim().ToLowerInvariant();
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }

    public static string GetDisplayTitle(string permission) => permission switch
    {
        FsInstances => L10n.T("perm_fs_instances_title"),
        FsFull => L10n.T("perm_fs_full_title"),
        Network => L10n.T("perm_network_title"),
        JvmAdvanced => L10n.T("perm_jvm_advanced_title"),
        AccountsManage => L10n.T("perm_accounts_manage_title"),
        _ => permission
    };

    public static string GetDescription(string permission) => permission switch
    {
        FsInstances => L10n.T("perm_fs_instances_desc"),
        FsFull => L10n.T("perm_fs_full_desc"),
        Network => L10n.T("perm_network_desc"),
        JvmAdvanced => L10n.T("perm_jvm_advanced_desc"),
        AccountsManage => L10n.T("perm_accounts_manage_desc"),
        _ => L10n.T("perm_unknown_desc")
    };
}

public static class PluginInstanceMapper
{
    public static PluginInstanceInfo FromModel(InstanceModel model) => new()
    {
        Id = model.Id ?? string.Empty,
        Name = model.Name ?? string.Empty,
        Version = model.Version ?? string.Empty,
        LoaderType = model.LoaderType ?? "Vanilla",
        LoaderVersion = model.LoaderVersion ?? string.Empty,
        Path = model.Path ?? string.Empty,
        Group = model.Group ?? string.Empty,
        IsRunning = model.IsRunning
    };
}

public sealed class PluginManifest
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = "1.0.0";
    public string Author { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public List<string> Permissions { get; init; } = new();
    public PluginRuntimeKind RuntimeKind { get; init; } = PluginRuntimeKind.Js;
    public string SourcePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string FileHash { get; init; } = string.Empty;
}

public sealed class PluginProfileActionDefinition
{
    public string PluginId { get; init; } = string.Empty;
    public string ActionId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public required Func<InstanceModel, Task> ExecuteAsync { get; init; }
}

public sealed class PluginProfileMenuItem : ObservableObject
{
    public PluginProfileMenuItem(
        string pluginId,
        string actionId,
        string title,
        IRelayCommand<object?> executeCommand)
    {
        PluginId = pluginId;
        ActionId = actionId;
        Title = title;
        ExecuteCommand = executeCommand;
    }

    public string PluginId { get; }
    public string ActionId { get; }
    public string Title { get; }
    public IRelayCommand<object?> ExecuteCommand { get; }
}

public sealed class BeforeLaunchResult
{
    public static readonly BeforeLaunchResult AllowedEmpty = new(false, null, Array.Empty<string>());

    public BeforeLaunchResult(
        bool cancelled,
        string? cancelReason,
        IReadOnlyList<string> extraJvmArgs,
        IReadOnlyDictionary<string, string>? envVars = null,
        IReadOnlyList<string>? extraGameArgs = null)
    {
        Cancelled = cancelled;
        CancelReason = cancelReason;
        ExtraJvmArgs = extraJvmArgs;
        EnvVars = envVars ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ExtraGameArgs = extraGameArgs ?? Array.Empty<string>();
    }

    public bool Cancelled { get; }
    public string? CancelReason { get; }
    public IReadOnlyList<string> ExtraJvmArgs { get; }
    public IReadOnlyDictionary<string, string> EnvVars { get; }
    public IReadOnlyList<string> ExtraGameArgs { get; }
}

public sealed class PluginStateEntry
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public bool TrustAccepted { get; set; }
    public string AcceptedHash { get; set; } = string.Empty;
    public List<string> GrantedPermissions { get; set; } = new();
    public List<string> RequestedPermissions { get; set; } = new();
}

public sealed class PluginsStateStore
{
    public int SchemaVersion { get; set; } = 3;
    public Dictionary<string, PluginStateEntry> Plugins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> SeededBundledPluginIds { get; set; } = new();
}

public sealed class PluginTrustPermissionItem
{
    public PluginTrustPermissionItem(string permission)
    {
        Permission = permission;
    }

    public string Permission { get; }
    public string Title => PluginPermissions.GetDisplayTitle(Permission);
    public string Description => PluginPermissions.GetDescription(Permission);
}

public sealed class PluginTrustRequest
{
    public required string PluginId { get; init; }
    public required string DisplayName { get; init; }
    public required string FileName { get; init; }
    public required string SourcePath { get; init; }
    public required string FileHash { get; init; }
    public PluginRuntimeKind RuntimeKind { get; init; } = PluginRuntimeKind.Js;
    public bool IsFileInstall { get; init; }
    public bool IsHashChanged { get; init; }
    public bool HasNewPermissions { get; init; }
    public IReadOnlyList<string> RequestedPermissions { get; init; } = Array.Empty<string>();
    public int BatchIndex { get; init; } = 1;
    public int BatchTotal { get; init; } = 1;
    public required TaskCompletionSource<bool> Completion { get; init; }
}

public sealed class PluginAuditEntry : ObservableObject
{
    public PluginAuditEntry(DateTime timestamp, string action, string detail, PluginAuditOutcome outcome)
    {
        Timestamp = timestamp;
        Action = action;
        Detail = detail;
        Outcome = outcome;
    }

    public DateTime Timestamp { get; }
    public string TimeDisplay => Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string Action { get; }
    public string Detail { get; }
    public PluginAuditOutcome Outcome { get; }
    public bool IsAlertOutcome => Outcome is PluginAuditOutcome.Denied or PluginAuditOutcome.Filtered or PluginAuditOutcome.Error;

    public string OutcomeLabel => Outcome switch
    {
        PluginAuditOutcome.Allowed => L10n.T("audit_allowed"),
        PluginAuditOutcome.Denied => L10n.T("audit_denied"),
        PluginAuditOutcome.Filtered => L10n.T("audit_filtered"),
        _ => L10n.T("audit_error")
    };

    internal void NotifyLocalizationChanged() => OnPropertyChanged(nameof(OutcomeLabel));
}

public partial class PluginPermissionItem : ObservableObject
{
    private readonly Action<string, bool> _onChanged;
    private bool _suppressNotify;

    public PluginPermissionItem(string permission, bool isGranted, Action<string, bool> onChanged)
    {
        Permission = permission;
        _isGranted = isGranted;
        _onChanged = onChanged;
    }

    public string Permission { get; }
    public string Title => PluginPermissions.GetDisplayTitle(Permission);
    public string Description => PluginPermissions.GetDescription(Permission);

    [ObservableProperty] private bool _isGranted;

    partial void OnIsGrantedChanged(bool value)
    {
        if (!_suppressNotify)
            _onChanged(Permission, value);
    }

    public void SetGrantedSilent(bool granted)
    {
        _suppressNotify = true;
        try
        {
            IsGranted = granted;
        }
        finally
        {
            _suppressNotify = false;
        }
    }

    public void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
    }
}

public sealed class PluginMetadataProbeResult
{
    public required PluginManifest Manifest { get; init; }
    public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; init; } = Array.Empty<PluginSettingSchema>();
    public string? ParseError { get; init; }
}

public partial class PluginSettingItem : ObservableObject
{
    private readonly Action<string, object?> _onChanged;
    private readonly Action<string> _onButton;
    private bool _suppressNotify;

    public PluginSettingItem(
        PluginSettingSchema schema,
        JsonElement? savedValue,
        Action<string, object?> onChanged,
        Action<string> onButton)
    {
        Schema = schema;
        _onChanged = onChanged;
        _onButton = onButton;

        Key = schema.Key;
        Kind = schema.Kind;
        Title = string.IsNullOrWhiteSpace(schema.Title) ? schema.Key : schema.Title;
        Description = schema.Description ?? string.Empty;
        Options = schema.Options.Count > 0 ? schema.Options : Array.Empty<string>();
        ButtonText = string.IsNullOrWhiteSpace(schema.ButtonText) ? Title : schema.ButtonText!;

        var minVal = schema.Min ?? -1_000_000d;
        var maxVal = schema.Max ?? 1_000_000d;
        if (maxVal < minVal) (minVal, maxVal) = (maxVal, minVal);
        MinDecimal = Convert.ToDecimal(minVal, CultureInfo.InvariantCulture);
        MaxDecimal = Convert.ToDecimal(maxVal, CultureInfo.InvariantCulture);
        StepDecimal = Convert.ToDecimal(schema.Step is > 0 ? schema.Step.Value : 1d, CultureInfo.InvariantCulture);

        _suppressNotify = true;
        ApplyValue(savedValue, schema.DefaultValue);
        _suppressNotify = false;
    }

    public PluginSettingSchema Schema { get; }
    public string Key { get; }
    public PluginSettingKind Kind { get; }
    public string Title { get; }
    public string Description { get; }
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool IsBool => Kind == PluginSettingKind.Bool;
    public bool IsString => Kind == PluginSettingKind.String;
    public bool IsNumber => Kind == PluginSettingKind.Number;
    public bool IsSelect => Kind == PluginSettingKind.Select;
    public bool IsButton => Kind == PluginSettingKind.Button;

    public decimal MinDecimal { get; }
    public decimal MaxDecimal { get; }
    public decimal StepDecimal { get; }
    public IReadOnlyList<string> Options { get; }
    public string ButtonText { get; }

    [ObservableProperty] private bool _boolValue;
    [ObservableProperty] private string _stringValue = string.Empty;
    [ObservableProperty] private decimal? _numberValue;
    [ObservableProperty] private string? _selectedOption;

    partial void OnBoolValueChanged(bool value)
    {
        if (!_suppressNotify && IsBool)
            _onChanged(Key, value);
    }

    partial void OnStringValueChanged(string value)
    {
        if (!_suppressNotify && IsString)
            _onChanged(Key, value ?? string.Empty);
    }

    partial void OnNumberValueChanged(decimal? value)
    {
        if (!_suppressNotify && IsNumber && value.HasValue)
            _onChanged(Key, Convert.ToDouble(value.Value, CultureInfo.InvariantCulture));
    }

    partial void OnSelectedOptionChanged(string? value)
    {
        if (!_suppressNotify && IsSelect)
            _onChanged(Key, value ?? string.Empty);
    }

    [RelayCommand]
    private void TriggerButton()
    {
        if (IsButton)
            _onButton(Key);
    }

    public void UpdateFromExternal(JsonElement element)
    {
        _suppressNotify = true;
        try
        {
            ApplyValue(element, Schema.DefaultValue);
        }
        finally
        {
            _suppressNotify = false;
        }
    }

    private void ApplyValue(JsonElement? savedValue, object? defaultValue)
    {
        switch (Kind)
        {
            case PluginSettingKind.Bool:
                BoolValue = savedValue is { ValueKind: JsonValueKind.True or JsonValueKind.False } b
                    ? b.GetBoolean()
                    : defaultValue is bool db && db;
                break;

            case PluginSettingKind.String:
                StringValue = savedValue is { ValueKind: JsonValueKind.String } s
                    ? s.GetString() ?? string.Empty
                    : defaultValue?.ToString() ?? string.Empty;
                break;

            case PluginSettingKind.Number:
                double num = 0;
                if (savedValue is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var parsed))
                {
                    num = parsed;
                }
                else if (defaultValue != null && double.TryParse(
                             Convert.ToString(defaultValue, CultureInfo.InvariantCulture),
                             NumberStyles.Float,
                             CultureInfo.InvariantCulture,
                             out var fallback))
                {
                    num = fallback;
                }

                var dec = Convert.ToDecimal(num, CultureInfo.InvariantCulture);
                if (dec < MinDecimal) dec = MinDecimal;
                if (dec > MaxDecimal) dec = MaxDecimal;
                NumberValue = dec;
                break;

            case PluginSettingKind.Select:
                var candidate = savedValue is { ValueKind: JsonValueKind.String } so
                    ? so.GetString()
                    : defaultValue?.ToString();
                if (!string.IsNullOrEmpty(candidate) && Options.Contains(candidate, StringComparer.Ordinal))
                    SelectedOption = candidate;
                else
                    SelectedOption = Options.FirstOrDefault();
                break;
        }
    }
}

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

internal static class PluginUiDispatch
{
    public static void Run(Action action)
    {
        if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Post(action);
    }
}

internal static class PluginJsonHelper
{
    public static JsonElement ToJsonElement(object? value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteValue(writer, value);
        }

        stream.Position = 0;
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonElement je:
                je.WriteTo(writer);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case string s:
                writer.WriteStringValue(s);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case float f:
                writer.WriteNumberValue(double.IsFinite(f) ? f : 0);
                break;
            case double d:
                writer.WriteNumberValue(double.IsFinite(d) ? d : 0);
                break;
            case decimal dec:
                writer.WriteNumberValue(dec);
                break;
            case IReadOnlyDictionary<string, object?> dict:
                writer.WriteStartObject();
                foreach (var kv in dict)
                {
                    writer.WritePropertyName(kv.Key);
                    WriteValue(writer, kv.Value);
                }
                writer.WriteEndObject();
                break;
            case System.Collections.IDictionary rawDict:
                writer.WriteStartObject();
                foreach (System.Collections.DictionaryEntry entry in rawDict)
                {
                    writer.WritePropertyName(entry.Key?.ToString() ?? string.Empty);
                    WriteValue(writer, entry.Value);
                }
                writer.WriteEndObject();
                break;
            case System.Collections.IEnumerable enumerable:
                writer.WriteStartArray();
                foreach (var item in enumerable)
                {
                    WriteValue(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
    }
}
