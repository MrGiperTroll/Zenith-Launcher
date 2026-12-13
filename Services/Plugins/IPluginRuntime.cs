using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

/// <summary>
/// Abstraction for a plugin execution backend (JavaScript via Jint in Stage 1, .NET AssemblyLoadContext in Stage 2).
/// </summary>
public interface IPluginRuntime : IDisposable
{
    PluginRuntimeKind Kind { get; }
    bool CanHandle(string filePath);

    /// <summary>
    /// Reads manifest and declarative settings schema safely without executing active plugin hooks.
    /// </summary>
    PluginMetadataProbeResult ProbeMetadata(string filePath);

    /// <summary>
    /// Instantiates and registers an active plugin instance.
    /// </summary>
    IPluginInstance Load(
        string filePath,
        string fileHash,
        IPluginHost host,
        Action<string, Exception> onRuntimeError);
}

public interface IPluginInstance : IDisposable
{
    PluginManifest Manifest { get; }
    IReadOnlyList<PluginSettingSchema> SettingsSchema { get; }
    IReadOnlyList<PluginProfileActionDefinition> ProfileActions { get; }
    bool SubscribesToLogReceived { get; }

    Control? CreateCustomSettingsView() => null;

    Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default);
    Task InvokeGameLaunchedAsync(PluginInstanceInfo instance);
    Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode);
    Task InvokeGameExitedAsync(PluginGameExitInfo exitInfo) => InvokeGameExitedAsync(exitInfo.Instance, exitInfo.ExitCode);
    void InvokeLogReceived(string line);
    void InvokeGameLog(PluginLogEntry entry) => InvokeLogReceived(entry.Message);
    Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance);
    Task InvokeInstanceDeletedAsync(string instanceId);
    Task InvokeInstanceSelectedAsync(PluginInstanceInfo? instance) => Task.CompletedTask;
    Task InvokeThemeChangedAsync(string accentHex) => Task.CompletedTask;
    Task InvokeLanguageChangedAsync(string languageCode) => Task.CompletedTask;
    void NotifySettingChanged(string key, object? value);
    Task InvokeSettingButtonAsync(string key);
}
