using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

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

    public static void Invoke(Action action)
    {
        if (Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Invoke(action);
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
