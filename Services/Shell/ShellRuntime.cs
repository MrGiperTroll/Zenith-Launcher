using System;
using System.Collections.Generic;
using System.Threading;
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

    private volatile bool _startupRefreshCompleted;
    private volatile bool _detached;
    private CancellationTokenSource? _startupDelayCts;
    private CancellationTokenSource? _shutdownCts;

    internal bool IsStartupRefreshCompleted => _startupRefreshCompleted;

    internal Task RefreshSessions(IAccountService accounts, Action refreshed)
    {
        var delayCts = new CancellationTokenSource();
        var shutdownCts = new CancellationTokenSource();
        _startupDelayCts = delayCts;
        _shutdownCts = shutdownCts;
        _startupRefreshCompleted = false;

        return Task.Run(async () =>
        {
            try
            {
                try
                {
                    await Task.Delay(3000, delayCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!_detached && !shutdownCts.IsCancellationRequested)
                {
                    // Launch requested before the startup delay elapsed.
                }

                if (_detached || shutdownCts.IsCancellationRequested)
                    return;

                var renewed = await accounts.RefreshAllSessionsAsync(shutdownCts.Token).ConfigureAwait(false);
                if (renewed > 0 && !_detached)
                    refreshed();
            }
            catch (OperationCanceledException) when (_detached || shutdownCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Startup session refresh crashed.", ex);
            }
            finally
            {
                _startupRefreshCompleted = true;
            }
        });
    }

    internal void TriggerImmediateSessionRefresh()
    {
        try { _startupDelayCts?.Cancel(); } catch (ObjectDisposedException) { }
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
        Func<string?, string?, string?> quickPlay, bool allowAdvancedArgs = false)
    {
        var argParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(options?.QuickPlayServer))
        {
            var server = options.QuickPlayServer.Trim();
            if (!PluginManager.HasControlChars(server) &&
                !server.StartsWith('-') &&
                server.IndexOfAny([' ', '\t', '"', '\'']) < 0)
            {
                var qp = quickPlay(version, server);
                if (!string.IsNullOrWhiteSpace(qp))
                    argParts.Add(qp);
            }
        }

        if (options?.ExtraGameArgs is { Count: > 0 })
        {
            var filtered = PluginManager.FilterGameArgs(options.ExtraGameArgs, allowAdvancedArgs);
            argParts.AddRange(filtered);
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
        _detached = true;
        try { _shutdownCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _startupDelayCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _shutdownCts?.Dispose(); } catch { }
        try { _startupDelayCts?.Dispose(); } catch { }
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

    private void OnSessionEnded(InstanceModel instance, string sessionId, int code, string[] tail, bool userStopped) =>
        _ = plugins.InvokeGameExitedAsync(instance, code, sessionId, tail, userStopped);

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
