using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ZenithLauncher.PluginApi;

namespace DotNetSamplePlugin;

[ZenithPlugin(
    "sample-dotnet-notes",
    "Launch Summary (.NET Example)",
    "1.0.0",
    Author = "ZenithLauncher",
    Description = "Example managed C# plugin with custom Avalonia UI panel, declarative settings, and profile context action.")]
public sealed class SampleDotNetPlugin : IZenithPlugin, ICustomSettingsViewPlugin
{
    private const string KeyShowToast = "showToast";
    private const string KeyNoteLabel = "noteLabel";

    private IPluginHost? _host;
    private bool _showToast = true;
    private string _noteLabel = "Managed plugin active";
    private int _launchCount;
    private TextBlock? _summaryBlock;

    public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; } =
    [
        new PluginSettingSchema
        {
            Key = KeyShowToast,
            Kind = PluginSettingKind.Bool,
            Title = "Show toast before launch",
            Description = "Displays a brief notification when a profile starts.",
            DefaultValue = true
        },
        new PluginSettingSchema
        {
            Key = KeyNoteLabel,
            Kind = PluginSettingKind.String,
            Title = "Launch note text",
            Description = "Shown in the pre-launch notification.",
            DefaultValue = "Managed plugin active"
        }
    ];

    public IReadOnlyList<PluginProfileActionDescriptor> ProfileActions { get; } =
    [
        new PluginProfileActionDescriptor
        {
            Id = "copy-profile-summary",
            Title = "Copy Profile Summary (.NET)"
        }
    ];

    public void Initialize(IPluginHost host)
    {
        _host = host;
        var config = host.LoadPluginConfig("sample-dotnet-notes");

        if (config.TryGetValue(KeyShowToast, out var toastEl) &&
            (toastEl.ValueKind == JsonValueKind.True || toastEl.ValueKind == JsonValueKind.False))
        {
            _showToast = toastEl.GetBoolean();
        }

        if (config.TryGetValue(KeyNoteLabel, out var labelEl) &&
            labelEl.ValueKind == JsonValueKind.String)
        {
            _noteLabel = labelEl.GetString() ?? _noteLabel;
        }
    }

    public Control? CreateSettingsView()
    {
        var title = new TextBlock
        {
            Text = "Managed Runtime Overview",
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold
        };
        title[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimaryBrush");
        title[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

        _summaryBlock = new TextBlock
        {
            Text = BuildSummaryText(),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        _summaryBlock[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextSecondaryBrush");
        _summaryBlock[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("AppFontFamily");

        var refreshBtn = new Button
        {
            Content = "Refresh snapshot",
            Height = 28,
            Padding = new Thickness(10, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        refreshBtn.Classes.Add("subBtn");
        refreshBtn.Click += (_, _) =>
        {
            if (_summaryBlock != null)
                _summaryBlock.Text = BuildSummaryText();
        };

        var stack = new StackPanel
        {
            Spacing = 6,
            Children = { title, _summaryBlock, refreshBtn }
        };

        var container = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Child = stack
        };
        container[!Border.BackgroundProperty] = new DynamicResourceExtension("CardAltBrush");
        container[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderDarkBrush");
        return container;
    }

    public void OnSettingChanged(string key, object? value)
    {
        if (string.Equals(key, KeyShowToast, StringComparison.Ordinal) && value is bool b)
        {
            _showToast = b;
        }
        else if (string.Equals(key, KeyNoteLabel, StringComparison.Ordinal) && value is string s)
        {
            _noteLabel = s;
        }
    }

    public Task OnBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default)
    {
        _launchCount++;
        if (_showToast && _host != null)
        {
            var note = string.IsNullOrWhiteSpace(_noteLabel) ? "Launch ready" : _noteLabel.Trim();
            _host.ShowToast($"{context.Instance.Name}: {note}");
        }

        return Task.CompletedTask;
    }

    public Task OnProfileActionAsync(string actionId, PluginInstanceInfo instance)
    {
        if (string.Equals(actionId, "copy-profile-summary", StringComparison.Ordinal) && _host != null)
        {
            var loader = string.IsNullOrWhiteSpace(instance.LoaderVersion)
                ? instance.LoaderType
                : $"{instance.LoaderType} {instance.LoaderVersion}";
            var summary = $"{instance.Name} | MC {instance.Version} | {loader} | {instance.Path}";
            _host.CopyTextToClipboard(summary);
            _host.ShowToast($"Copied summary for {instance.Name}");
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _summaryBlock = null;
        _host = null;
    }

    private string BuildSummaryText()
    {
        if (_host == null)
            return "Host not initialized.";

        var count = _host.GetInstances().Count;
        var selected = _host.GetSelectedInstance()?.Name ?? "None";
        return $"Launcher {_host.LauncherVersion} | Profiles: {count} | Selected: {selected} | Launches: {_launchCount}";
    }
}
