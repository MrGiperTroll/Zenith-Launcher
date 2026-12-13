using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Services.Shell;

internal sealed class ShellRuntime(ILaunchService launch, PluginManager plugins, Action gameStopped,
    IInstanceService instances, Action instancesChanged)
{
    public static void InitializePresence(Func<bool> enabled)
    {
        Task.Run(() =>
        {
            try
            {
                DiscordPresenceService.Initialize(enabled());
                DiscordPresenceService.SetBrowsingProfiles();
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Discord RPC background init failed", ex);
            }
        });
    }

    public static void RefreshSessions(IAccountService accounts, Action refreshed)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000).ConfigureAwait(false);
                var renewed = await accounts.RefreshAllSessionsAsync().ConfigureAwait(false);
                if (renewed > 0)
                    refreshed();
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Startup session refresh crashed.", ex);
            }
        });
    }

    public static void SetPresenceEnabled(bool value)
    {
        if (!value)
        {
            DiscordPresenceService.Shutdown();
            LauncherLog.Info("Discord RPC: disabled via settings toggle.");
        }
        else
        {
            DiscordPresenceService.Initialize(true);
            DiscordPresenceService.SetBrowsingProfiles();
            LauncherLog.Info("Discord RPC: enabled via settings toggle.");
        }
    }

    private void OnInstanceCreated(InstanceModel instance) => _ = plugins.InvokeInstanceCreatedAsync(instance);
    private void OnInstanceDeleted(string id) => _ = plugins.InvokeInstanceDeletedAsync(id);

    public static string? PluginArguments(string version, PluginLaunchOptions? options,
        Func<string?, string?, string?> quickPlay)
    {
        var argParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(options?.QuickPlayServer))
        {
            var qp = quickPlay(version, options.QuickPlayServer);
            if (!string.IsNullOrWhiteSpace(qp))
                argParts.Add(qp);
        }

        if (options?.ExtraGameArgs is { Count: > 0 })
        {
            foreach (var arg in options.ExtraGameArgs)
            {
                if (!string.IsNullOrWhiteSpace(arg))
                    argParts.Add(arg.Trim());
            }
        }

        return argParts.Count > 0 ? string.Join(' ', argParts) : null;
    }

    public void Attach()
    {
        launch.GameLaunched += OnGameStarted;
        launch.GameExited += OnGameStopped;
        if (launch is IGameOutputSource source)
        {
            source.SessionStarted += OnSessionStarted;
            source.GameLog += plugins.InvokeGameLog;
            source.SessionEnded += OnSessionEnded;
        }
        else launch.LogReceived += plugins.InvokeLogReceived;

        instances.InstancesChanged += instancesChanged;
        instances.InstanceCreated += OnInstanceCreated;
        instances.InstanceDeleted += OnInstanceDeleted;
    }

    public void Detach()
    {
        instances.InstanceCreated -= OnInstanceCreated;
        instances.InstanceDeleted -= OnInstanceDeleted;
        instances.InstancesChanged -= instancesChanged;
        launch.GameLaunched -= OnGameStarted;
        launch.GameExited -= OnGameStopped;
        if (launch is IGameOutputSource source)
        {
            source.SessionStarted -= OnSessionStarted;
            source.GameLog -= plugins.InvokeGameLog;
            source.SessionEnded -= OnSessionEnded;
        }
        else launch.LogReceived -= plugins.InvokeLogReceived;
    }

    private void OnSessionStarted(InstanceModel instance, string sessionId) =>
        _ = plugins.InvokeGameLaunchedAsync(instance, sessionId);

    private void OnSessionEnded(InstanceModel instance, string sessionId, int code, string[] tail) =>
        _ = plugins.InvokeGameExitedAsync(instance, code, sessionId, tail);

    private void OnGameStarted(InstanceModel instance, string accountType)
    {
        DiscordPresenceService.SetPlaying(instance.Name, instance.Version, accountType, DateTime.UtcNow);
        if (launch is not IGameOutputSource) _ = plugins.InvokeGameLaunchedAsync(instance);
    }

    private void OnGameStopped(InstanceModel instance, int code)
    {
        DiscordPresenceService.SetBrowsingProfiles();
        if (launch is not IGameOutputSource) _ = plugins.InvokeGameExitedAsync(instance, code);
        gameStopped();
    }
}
