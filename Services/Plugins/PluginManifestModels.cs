using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
    public static PluginInstanceInfo FromModel(InstanceModel model) => FromModel(model, "");

    internal static PluginInstanceInfo FromModel(InstanceModel model, string sessionId) => new()
    {
        LaunchSessionId = sessionId,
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

public sealed class PluginMetadataProbeResult
{
    public required PluginManifest Manifest { get; init; }
    public IReadOnlyList<PluginSettingSchema> SettingsSchema { get; init; } = Array.Empty<PluginSettingSchema>();
    public string? ParseError { get; init; }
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
