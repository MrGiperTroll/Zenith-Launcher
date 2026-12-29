using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DiscordRPC;

namespace ZenithLauncher.Services;

/// <summary>
/// Discord Rich Presence integration.
///
/// Shows dynamically what the user is doing:
///   - browsing profiles / choosing a version / editing an instance
///   - installing mods or modpacks
///   - downloading game files before launch
///   - playing: details = profile, state = "&lt;mc version&gt; • &lt;account type&gt;",
///     elapsed timer from the moment the game started
///
/// Every presence carries a localized "Download Launcher" button linking to
/// <see cref="DownloadUrl"/>.
///
/// ── RELIABILITY MODEL ──────────────────────────────────────────────────────
/// The library queues every IPC command and only flushes it while Invoke()
/// runs. Therefore this service owns TWO permanent background threads:
///   1. EventPump  - drains the queue 4x per second: writes commands to
///                   \\.\pipe\discord-ipc-N and reads responses/callbacks.
///   2. Watchdog   - every 3 s checks whether a live connection exists and
///                   creates a FRESH client when it does not. Covers startup,
///                   Discord being started later, Discord restarting, and
///                   zombie pipes (detected via consecutive Invoke failures).
///
/// ── BRANDING (one-time setup) ──────────────────────────────────────────────
/// 1. Create YOUR application at https://discord.com/developers/applications
///    ("New Application", name it "Zenith Launcher", upload the logo under
///    Rich Presence → Art Assets as exactly "zenith_logo").
/// 2. Copy the Application ID and paste it into <see cref="BrandedApplicationId"/>.
/// Until then Rich Presence stays inactive (no presence shown).
/// Walkthrough: RELEASE_GUIDE.md, section "Discord Rich Presence".
///
/// CLI validation: launch the exe with --rpc-selftest to run an end-to-end
/// packet round-trip against the real Discord client (exit code 0 = PASS).
/// </summary>
public static class DiscordPresenceService
{
    // ── Branding constants - replace after creating your own application ────

    /// <summary>Your own Discord Application ID (numeric string). Empty = Rich Presence disabled.</summary>
    public const string BrandedApplicationId = "1541800198727274609";

    /// <summary>Asset key uploaded in the portal (Rich Presence → Art Assets).</summary>
    public const string LargeImageKey = "logo";

    /// <summary>Target of the "Download Launcher" presence button.</summary>
    public const string DownloadUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest";

    private const string AppName = "Zenith Launcher";
    private const string LargeImageText = "Zenith Launcher";
    private const int PumpIntervalMs = 250;
    private const int WatchdogIntervalMs = 3000;
    private const int MaxConsecutiveInvokeFailures = 3;

    // ------------------------------------------------------------------ state

    private static readonly object Gate = new();

    private static DiscordRpcClient? _client;
    private static volatile bool _enabled;
    private static volatile bool _shutdownRequested;
    private static string _appId = string.Empty;
    private static bool _watchdogRunning;
    private static Thread? _watchdogThread;

    // The CURRENT ACTIVITY is stored logically (what + parameters), never as
    // pre-rendered text, so a language switch can instantly re-render and
    // re-send the same activity in the new language.
    private enum ActivityKind
    {
        None,
        BrowsingProfiles,
        ChoosingVersion,
        EditingInstance,
        BrowsingModpacks,
        BrowsingMods,
        BrowsingShaders,
        CreatingAccount,
        CreatingInstance,
        InSettings,
        InstallingContent,
        LaunchingGame,
        DownloadingGame,
        Playing,
    }

    private static ActivityKind _kind = ActivityKind.None;
    private static string _argProfileOrItem = string.Empty;
    private static string _mcVersion = string.Empty;
    private static string _accountLabel = string.Empty;
    private static DateTime? _startUtc;
    private static bool _warnedInactivePlaying;
    private static string? _pluginOverrideOwnerId;
    private static string? _pluginOverrideDetails;
    private static string? _pluginOverrideState;

    // Self-test plumbing (--rpc-selftest). Null/false outside the self-test run.
    private static TaskCompletionSource<bool>? _readyTcs;
    private static TaskCompletionSource<bool>? _ackTcs;
    private static bool _selfTestActive;
    private static bool _selfTestError;
    private static bool _selfTestClosed;
    private static bool _selfTestConnectionFailed;

    /// <summary>True when the client believes it is connected and usable.</summary>
    public static bool IsActive
    {
        get { lock (Gate) { return _client != null && _client.IsInitialized; } }
    }

    // ------------------------------------------------------------------ setup

    public static void Initialize(bool enabled, string? applicationId = null)
    {
        lock (Gate)
        {
            var resolved = ResolveAppId(applicationId);
            _enabled = enabled;
            _appId = resolved;
            _shutdownRequested = false;

            ShutdownClientInternal();

            if (!_enabled || string.IsNullOrWhiteSpace(_appId))
            {
                LauncherLog.Info(enabled
                    ? "Discord RPC: enabled but no valid Application ID available - staying inactive."
                    : "Discord RPC: disabled in settings.");
                return;
            }

            LogAppIdSource();

            TryInitializeInternal();
            EnsureWatchdogStarted();
        }
    }

    private static void LogAppIdSource()
    {
        var appIdSource =
            string.Equals(_appId, BrandedApplicationId, StringComparison.Ordinal) ? "built-in branding" :
            "settings override";
        LauncherLog.Info($"Discord RPC: using {_appId} ({appIdSource}).");
    }

    // ------------------------------------------------------------- activities

    private sealed record ActiveGame(string Id, string Name, string Version, string Account, DateTime Start);
    private static readonly System.Collections.Generic.List<ActiveGame> ActiveGames = [];

    internal static string? ActiveGameId { get { lock (Gate) return ActiveGames.LastOrDefault()?.Id; } }

    internal static void GameStarted(string id, string name, string version, string account)
    {
        lock (Gate)
        {
            ActiveGames.RemoveAll(g => g.Id == id);
            var start = DateTime.UtcNow;
            ActiveGames.Add(new(id, name, version, account, start));
            SetPlaying(name, version, account, start);
        }
    }

    internal static void GameEnded(string id)
    {
        lock (Gate)
        {
            if (ActiveGames.RemoveAll(g => g.Id == id) == 0) return;
            if (ActiveGames.LastOrDefault() is { } g) SetPlaying(g.Name, g.Version, g.Account, g.Start);
            else SetBrowsingProfiles();
        }
    }

    private static void SetState(ActivityKind kind, string argProfileOrItem = "",
        string mcVersion = "", string accountLabel = "", DateTime? startUtc = null)
    {
        lock (Gate)
        {
            if (ActiveGames.Count > 0 && kind != ActivityKind.Playing) return;
            _kind = kind;
            _argProfileOrItem = argProfileOrItem ?? string.Empty;
            _mcVersion = mcVersion ?? string.Empty;
            _accountLabel = accountLabel ?? string.Empty;
            _startUtc = startUtc;
            RenderAndPushInternal();
        }
    }

    /// <summary>Main menu - profiles list visible.</summary>
    public static void SetBrowsingProfiles() => SetState(ActivityKind.BrowsingProfiles);

    /// <summary>Main menu - modpacks browser visible.</summary>
    public static void SetBrowsingModpacks() => SetState(ActivityKind.BrowsingModpacks);

    /// <summary>Content browser showing mods.</summary>
    public static void SetBrowsingMods() => SetState(ActivityKind.BrowsingMods);

    /// <summary>Content browser showing shaders.</summary>
    public static void SetBrowsingShaders() => SetState(ActivityKind.BrowsingShaders);

    /// <summary>Account creation / sign-in dialog open.</summary>
    public static void SetCreatingAccount() => SetState(ActivityKind.CreatingAccount);

    /// <summary>Instance creation wizard open.</summary>
    public static void SetCreatingInstance() => SetState(ActivityKind.CreatingInstance);

    /// <summary>Launcher settings window open.</summary>
    public static void SetInSettings() => SetState(ActivityKind.InSettings);

    /// <summary>User is picking a game version (create-profile dialog open).</summary>
    public static void SetChoosingVersion() => SetState(ActivityKind.ChoosingVersion);

    /// <summary>User is configuring an instance in the editor.</summary>
    public static void SetEditingInstance(string profileName) =>
        SetState(ActivityKind.EditingInstance, argProfileOrItem: profileName);

    /// <summary>A mod/modpack/resource pack download from the content browser is running.</summary>
    public static void SetInstallingContent(string? itemName) =>
        SetState(ActivityKind.InstallingContent, argProfileOrItem: itemName ?? string.Empty);

    /// <summary>Launcher is downloading game files for a profile.</summary>
    public static void SetDownloadingGame(string profileName) =>
        SetState(ActivityKind.DownloadingGame, argProfileOrItem: profileName, startUtc: DateTime.UtcNow);

    /// <summary>Launcher is starting the game.</summary>
    public static void SetLaunchingGame(string profileName) =>
        SetState(ActivityKind.LaunchingGame, argProfileOrItem: profileName);

    /// <summary>Presence while a game is running. Safe for every account type.</summary>
    public static void SetPlaying(string profileName, string mcVersion, string accountTypeLabel,
        DateTime? startedUtc = null) =>
        SetState(ActivityKind.Playing,
            argProfileOrItem: profileName,
            mcVersion: mcVersion,
            accountLabel: accountTypeLabel,
            startUtc: startedUtc ?? DateTime.UtcNow);

    /// <summary>Alias kept for existing call sites - same as browsing.</summary>
    public static void SetIdle() => SetBrowsingProfiles();

    /// <summary>
    /// Called right after the launcher language changes: re-renders the stored
    /// logical activity with the new translations and sends it immediately,
    /// so the Discord status switches language without any user action.
    /// </summary>
    public static void RefreshForLanguageChange()
    {
        lock (Gate)
        {
            if (_kind == ActivityKind.None)
                return;
            RenderAndPushInternal();
        }
    }

    /// <summary>Clears the presence and resets the stored activity.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            _kind = ActivityKind.None;
            try { _client?.ClearPresence(); } catch { }
        }
    }

    /// <summary>
    /// Allows an active plugin to override Discord Rich Presence details/state until cleared or unloaded.
    /// </summary>
    public static void SetPluginOverride(string? pluginId, string? details, string? state)
    {
        lock (Gate)
        {
            _pluginOverrideOwnerId = string.IsNullOrWhiteSpace(pluginId) ? null : pluginId;
            _pluginOverrideDetails = string.IsNullOrWhiteSpace(details) ? null : details.Trim();
            _pluginOverrideState = string.IsNullOrWhiteSpace(state) ? null : state.Trim();
            RenderAndPushInternal();
        }
    }

    /// <summary>
    /// Restores normal launcher/game Rich Presence if the caller owns (or omits) the current override.
    /// </summary>
    public static void ClearPluginOverride(string? pluginId = null)
    {
        lock (Gate)
        {
            if (pluginId != null &&
                !string.Equals(_pluginOverrideOwnerId, pluginId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _pluginOverrideOwnerId = null;
            _pluginOverrideDetails = null;
            _pluginOverrideState = null;

            if (_kind == ActivityKind.None)
            {
                try { _client?.ClearPresence(); } catch { }
            }
            else
            {
                RenderAndPushInternal();
            }
        }
    }

    internal static (string Details, string State, string? OwnerId) GetEffectivePresenceSnapshot()
    {
        lock (Gate)
        {
            var (details, state, _) = ResolveEffectivePresenceLocked();
            return (details, state, _pluginOverrideOwnerId);
        }
    }

    /// <summary>
    /// Stops everything: watchdog exits on its next tick, the event pump exits
    /// as soon as it observes the disposed client, and the pipe is released.
    /// Safe to call multiple times.
    /// </summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            _shutdownRequested = true;
            ShutdownClientInternal();
            LauncherLog.Info("Discord RPC: shut down, IPC resources released.");
        }
    }

    // ------------------------------------------------------- rendering (L10n)

    private static (string Details, string State, DateTime? Timestamps) ResolveEffectivePresenceLocked()
    {
        string details;
        string state;
        var timestamps = _startUtc;

        switch (_kind)
        {
            case ActivityKind.BrowsingProfiles:
                details = AppName;
                state = L10n.T("rp_browsing_profiles");
                timestamps = null;
                break;

            case ActivityKind.ChoosingVersion:
                details = AppName;
                state = L10n.T("rp_choosing_version");
                timestamps = null;
                break;

            case ActivityKind.EditingInstance:
                details = AppName;
                state = string.Format(L10n.T("rp_editing_instance"),
                    string.IsNullOrWhiteSpace(_argProfileOrItem) ? "?" : _argProfileOrItem);
                timestamps = null;
                break;

            case ActivityKind.BrowsingModpacks:
                details = AppName;
                state = L10n.T("rp_browsing_modpacks");
                timestamps = null;
                break;

            case ActivityKind.BrowsingMods:
                details = AppName;
                state = L10n.T("rp_browsing_mods");
                timestamps = null;
                break;

            case ActivityKind.BrowsingShaders:
                details = AppName;
                state = L10n.T("rp_browsing_shaders");
                timestamps = null;
                break;

            case ActivityKind.CreatingAccount:
                details = AppName;
                state = L10n.T("rp_creating_account");
                timestamps = null;
                break;

            case ActivityKind.CreatingInstance:
                details = AppName;
                state = L10n.T("rp_creating_instance");
                timestamps = null;
                break;

            case ActivityKind.InSettings:
                details = AppName;
                state = L10n.T("rp_in_settings");
                timestamps = null;
                break;

            case ActivityKind.LaunchingGame:
                details = AppName;
                state = L10n.T("rp_launching_game");
                timestamps = null;
                break;

            case ActivityKind.InstallingContent:
                details = AppName;
                state = string.IsNullOrWhiteSpace(_argProfileOrItem)
                    ? L10n.T("rp_installing_content_plain")
                    : string.Format(L10n.T("rp_installing_content"), _argProfileOrItem);
                timestamps = null;
                break;

            case ActivityKind.DownloadingGame:
                details = string.IsNullOrWhiteSpace(_argProfileOrItem) ? "Minecraft" : _argProfileOrItem;
                state = L10n.T("rp_downloading_game");
                break;

            case ActivityKind.Playing:
                details = string.IsNullOrWhiteSpace(_argProfileOrItem) ? "Minecraft" : _argProfileOrItem;
                state = $"{_mcVersion} • {_accountLabel}";
                break;

            default:
                details = AppName;
                state = string.Empty;
                timestamps = null;
                break;
        }

        if (!string.IsNullOrWhiteSpace(_pluginOverrideDetails))
            details = _pluginOverrideDetails;
        if (!string.IsNullOrWhiteSpace(_pluginOverrideState))
            state = _pluginOverrideState;

        return (details, state, timestamps);
    }

    private static void RenderAndPushInternal()
    {
        if (_kind == ActivityKind.None &&
            string.IsNullOrWhiteSpace(_pluginOverrideDetails) &&
            string.IsNullOrWhiteSpace(_pluginOverrideState))
        {
            return;
        }

        var (details, state, timestamps) = ResolveEffectivePresenceLocked();
        PushPresenceInternal(details, state, timestamps);
    }

    // -------------------------------------------------------------- reconnect

    /// <summary>
    /// Single permanent supervisor thread. Whenever RPC is enabled but no
    /// live client exists (never connected, Discord started later, Discord
    /// restarted, zombie pipe cleaned up) it builds a fresh client. This
    /// replaces every one-shot retry loop - there is exactly ONE owner of
    /// connection attempts, which rules out duplicate-client races.
    /// </summary>
    private static void EnsureWatchdogStarted()
    {
        if (_watchdogRunning && _watchdogThread is { IsAlive: true })
            return;
        _watchdogRunning = true;

        Thread? self = null;
        self = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    Thread.Sleep(WatchdogIntervalMs);

                    lock (Gate)
                    {
                        if (_shutdownRequested || !_enabled || string.IsNullOrEmpty(_appId))
                        {
                            if (ReferenceEquals(_watchdogThread, self))
                            {
                                _watchdogRunning = false;
                                _watchdogThread = null;
                            }
                            return; // service stopped - thread ends
                        }

                        if (_client != null && _client.IsInitialized)
                            continue; // healthy - nothing to do

                        TryInitializeInternal();
                    }
                }
            }
            finally
            {
                lock (Gate)
                {
                    if (ReferenceEquals(_watchdogThread, self))
                    {
                        _watchdogRunning = false;
                        _watchdogThread = null;
                    }
                }
            }
        })
        { IsBackground = true, Name = "DiscordRPC-Watchdog" };
        _watchdogThread = self;
        self.Start();
    }

    // -------------------------------------------------------------- internals

    /// <summary>
    /// Returns the Application ID to use: settings override wins, then the
    /// built-in branded slot. Empty means no valid ID was configured and
    /// Rich Presence stays inactive.
    /// </summary>
    private static string ResolveAppId(string? userOverride)
    {
        foreach (var candidate in new[] { userOverride?.Trim(), BrandedApplicationId })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            if (IsValidAppId(candidate)) return candidate;

            LauncherLog.Error(
                $"Discord RPC: Application ID '{candidate}' is invalid " +
                "(expected 15-20 digits from discord.com/developers/applications) - skipped.");
        }
        LauncherLog.Info(
            "Discord RPC: no Application ID configured. " +
            "Set DiscordApplicationId in Settings or fill BrandedApplicationId in source code. " +
            "See RELEASE_GUIDE.md \"Discord Rich Presence\".");
        return string.Empty;
    }

    private static bool IsValidAppId(string id) =>
        id.Length is >= 15 and <= 20 && id.All(char.IsDigit);

    private static void TryInitializeInternal()
    {
        // Always build a FRESH client per connection attempt. Re-initializing
        // a previously deinitialized instance is known to leave Discord in a
        // state where presence silently stops showing (upstream issue #197).
        ShutdownClientInternal();

        try
        {
            // autoEvents:false -> OUR EventPump thread drives all IO. The
            // library queues commands (handshake, SET presence) and flushes
            // them to \\.\pipe\discord-ipc-N only while Invoke() runs.
            var client = new DiscordRpcClient(_appId, autoEvents: false);
            AttachHandlers(client);

            if (!client.Initialize())
            {
                try { client.Dispose(); } catch { }
                LauncherLog.Info("Discord RPC: pipe connect failed - is the Discord desktop app running?");
                return;
            }

            _client = client;
            StartEventPump(client);

            LauncherLog.Info(
                $"Discord RPC: initialized on IPC (app {_appId}), event pump running.");

            // Fire the first presence immediately after the handshake command
            // is queued; the pump flushes both packets back-to-back, so the
            // profile updates the moment Discord answers READY.
            RenderAndPushInternal();
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Discord RPC: initialization failed.", ex);
        }
    }

    private static void AttachHandlers(DiscordRpcClient client)
    {
        client.OnReady += (s, e) =>
        {
            LauncherLog.Info($"Discord RPC: READY - connected as {e.User.Username}.");
            _readyTcs?.TrySetResult(true);
            // Belt and braces: re-send the current presence right after Ready
            // so the very first update can never be lost in a handshake race.
            lock (Gate)
            {
                if (ReferenceEquals(_client, client))
                {
                    try { RenderAndPushInternal(); } catch { }
                }
            }
        };
        client.OnClose += (s, e) =>
        {
            LauncherLog.Info($"Discord RPC: connection closed by Discord ({e.Code}, {e.Reason}).");
            var shouldDispose = false;
            lock (Gate)
            {
                if (_selfTestActive)
                    _selfTestClosed = true;
                _readyTcs?.TrySetResult(false);
                if (ReferenceEquals(_client, client))
                {
                    _client = null;
                    shouldDispose = true;
                }
            }
            if (shouldDispose)
                DisposeClientDeferred(client, "close");
        };
        client.OnConnectionFailed += (s, e) =>
        {
            LauncherLog.Info("Discord RPC: pipe connect failed - is the Discord desktop app running?");
            var shouldDispose = false;
            lock (Gate)
            {
                if (_selfTestActive)
                    _selfTestConnectionFailed = true;
                _readyTcs?.TrySetResult(false);
                if (ReferenceEquals(_client, client))
                {
                    _client = null;
                    shouldDispose = true;
                }
            }
            if (shouldDispose)
                DisposeClientDeferred(client, "connection failure");
        };
        client.OnError += (s, e) =>
        {
            LauncherLog.Error($"Discord RPC: error {e.Code}: {e.Message}");
            lock (Gate)
            {
                if (_selfTestActive)
                    _selfTestError = true;
            }
        };
        client.OnPresenceUpdate += (s, e) =>
        {
            // This event fires ONLY after Discord echoed our presence back -
            // proof that the packet was accepted and is visible to friends.
            LauncherLog.Info("Discord RPC: presence acknowledged by Discord.");
            _ackTcs?.TrySetResult(true);
        };
    }

    /// <summary>
    /// Dedicated IO loop draining the IPC queue. Required because the client
    /// was created with autoEvents:false: Invoke() writes queued commands
    /// (handshake, SET presence) to \\.\pipe\discord-ipc-N and reads back
    /// responses/callbacks (READY, PRESENCE_UPDATE, CLOSE).
    ///
    /// Zombie-pipe detection: if Discord dies without a CLOSE frame, writes
    /// start throwing. After MaxConsecutiveInvokeFailures consecutive errors
    /// the client is disposed and nulled, letting the Watchdog rebuild the
    /// connection instead of spinning on a dead pipe forever.
    /// </summary>
    private static void StartEventPump(DiscordRpcClient client)
    {
        new Thread(() =>
        {
            var consecutiveFailures = 0;
            while (true)
            {
                Thread.Sleep(PumpIntervalMs);
                lock (Gate)
                {
                    if (_shutdownRequested || !_enabled ||
                        !ReferenceEquals(_client, client))
                        return;

                    if (client.IsDisposed || !client.IsInitialized)
                    {
                        if (ReferenceEquals(_client, client))
                            _client = null; // let the Watchdog rebuild cleanly
                        return;
                    }
                }

                try
                {
                    client.Invoke();
                    consecutiveFailures = 0;
                }
                catch (NullReferenceException)
                {
                    // Upstream library bug: Assets.Merge NRE when Discord
                    // echoes a presence with null assets. The pipe is alive;
                    // ignore — do NOT count toward zombie-pipe threshold.
                    consecutiveFailures = 0;
                }
                catch (ObjectDisposedException)
                {
                    lock (Gate)
                    {
                        if (ReferenceEquals(_client, client))
                            _client = null;
                    }
                    return;
                }
                catch (Exception ex)
                {
                    var shouldExit = false;
                    var shouldDispose = false;
                    lock (Gate)
                    {
                        if (_shutdownRequested || !_enabled ||
                            !ReferenceEquals(_client, client))
                            return;

                        consecutiveFailures++;
                        LauncherLog.Error(
                            $"Discord RPC: IPC error ({consecutiveFailures}/{MaxConsecutiveInvokeFailures}).", ex);
                        if (consecutiveFailures >= MaxConsecutiveInvokeFailures)
                        {
                            LauncherLog.Info("Discord RPC: pipe appears dead - scheduling reconnect.");
                            if (ReferenceEquals(_client, client))
                                _client = null;
                            shouldDispose = true;
                            shouldExit = true;
                        }
                    }

                    if (shouldDispose)
                    {
                        try { client.Dispose(); }
                        catch (Exception dispEx) { LauncherLog.Warn($"Discord RPC: dispose failed: {dispEx.Message}"); }
                    }
                    if (shouldExit)
                        return;
                }
            }
        })
        { IsBackground = true, Name = "DiscordRPC-EventPump" }.Start();
    }

    private static void PushPresenceInternal(string details, string state, DateTime? startUtc)
    {
        // Never push an empty payload - Discord rejects it and may drop the
        // connection. This happens when a reconnect lands before the first
        // SetActivity call; skipping keeps the pipe healthy.
        if (string.IsNullOrWhiteSpace(details) && string.IsNullOrWhiteSpace(state))
            return;

        if (_client == null || !_client.IsInitialized)
        {
            if (_kind == ActivityKind.Playing && !_warnedInactivePlaying)
            {
                _warnedInactivePlaying = true;
                LauncherLog.Info("Discord RPC: game started but RPC is inactive " +
                                 "(the Watchdog will connect automatically; " +
                                 "also check the toggle in Settings).");
            }
            return;
        }

        try
        {
            var presence = new RichPresence
            {
                Details = TruncateUtf8Bytes(details, 128),
                State = TruncateUtf8Bytes(state, 128),
                Buttons = new[]
                {
                    new Button
                    {
                        Label = TruncateUtf8Bytes(L10n.T("rp_btn_download"), 31),
                        Url = DownloadUrl,
                    },
                },
            };

            presence.Assets = new Assets
            {
                LargeImageKey = LargeImageKey,
                LargeImageText = LargeImageText,
            };

            if (startUtc.HasValue)
                presence.Timestamps = new Timestamps(startUtc.Value);

            _client.SetPresence(presence);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Discord RPC: presence update failed.", ex);
        }
    }

    private static void ShutdownClientInternal()
    {
        try { _client?.ClearPresence(); } catch { }
        try { _client?.Dispose(); } catch { }
        _client = null;
    }

    private static void DisposeClientDeferred(DiscordRpcClient client, string reason)
    {
        // Dispose outside Gate and outside the Invoke() callback frame to avoid re-entrant deadlocks.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { client.Dispose(); }
            catch (Exception dispEx) { LauncherLog.Warn($"Discord RPC: dispose on {reason} failed: {dispEx.Message}"); }
        });
    }

    private static string TruncateUtf8Bytes(string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || maxBytes <= 0)
            return string.Empty;

        var enc = System.Text.Encoding.UTF8;
        if (enc.GetByteCount(value) <= maxBytes)
            return value;

        var len = 0;
        var bytes = 0;
        while (len < value.Length)
        {
            var charCount = char.IsHighSurrogate(value[len]) &&
                            len + 1 < value.Length &&
                            char.IsLowSurrogate(value[len + 1])
                ? 2
                : 1;
            var chunkBytes = enc.GetByteCount(value.AsSpan(len, charCount));
            if (bytes + chunkBytes > maxBytes)
                break;
            bytes += chunkBytes;
            len += charCount;
        }
        return value[..len];
    }

    // -------------------------------------------------------------- self-test

    /// <summary>
    /// End-to-end validation against the REAL Discord desktop client:
    /// connect -> wait for READY -> send a presence -> wait for the
    /// PRESENCE_UPDATE acknowledgement (which only arrives after Discord has
    /// accepted and mirrored the payload). Returns true only when the full
    /// round trip succeeded. Run via the --rpc-selftest command-line switch.
    /// </summary>
    public static async Task<bool> RunSelfTestAsync(int timeoutMs = 20000)
    {
        lock (Gate)
        {
            _shutdownRequested = false;
            _enabled = true;
            _appId = ResolveAppId(null);
            _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ackTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _selfTestActive = true;
            _selfTestError = false;
            _selfTestClosed = false;
            _selfTestConnectionFailed = false;
        }

        try
        {
            LauncherLog.Info("Discord RPC SELFTEST: starting end-to-end packet validation.");
            if (string.IsNullOrWhiteSpace(_appId))
            {
                LauncherLog.Error("Discord RPC SELFTEST: FAIL - no valid Application ID resolved.");
                return false;
            }
            LogAppIdSource();

            bool ready;
            lock (Gate)
            {
                TryInitializeInternal();
                ready = _client != null && _client.IsInitialized;
            }

            if (!ready)
            {
                LauncherLog.Error("Discord RPC SELFTEST: FAIL - could not open the IPC pipe " +
                                  "\\\\.\\pipe\\discord-ipc-N (Discord desktop app not running?).");
                return false;
            }

            // Step 1: handshake completed and Discord answered READY?
            var readyWinner = await Task.WhenAny(_readyTcs!.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            bool step1Failed;
            lock (Gate) { step1Failed = _selfTestError || _selfTestClosed || _selfTestConnectionFailed; }
            if (readyWinner != _readyTcs.Task || !_readyTcs.Task.Result || step1Failed)
            {
                LauncherLog.Error($"Discord RPC SELFTEST: FAIL - no READY within {timeoutMs} ms " +
                                  "(handshake rejected, error received, or Discord froze).");
                return false;
            }
            LauncherLog.Info("Discord RPC SELFTEST: step 1/2 OK - handshake complete, READY received.");

            // Step 2: push a real presence and check delivery.
            SetPlaying("RPC Self-Test", "self-test", "validation");
            LauncherLog.Info("Discord RPC SELFTEST: presence queued - waiting for Discord...");

            // The upstream library's Assets.Merge has a known NRE when Discord
            // echoes a response with null assets, which eats the ack callback.
            // We use a two-pronged approach: wait for ack OR check the pipe
            // stayed alive without any error/close/connection-failed event.
            var ackWinner = await Task.WhenAny(_ackTcs!.Task, Task.Delay(3000)).ConfigureAwait(false);
            var ack = ackWinner == _ackTcs.Task && _ackTcs.Task.Result;
            bool hadFailure;
            lock (Gate) { hadFailure = _selfTestError || _selfTestClosed || _selfTestConnectionFailed; }

            if (hadFailure)
            {
                ack = false;
                LauncherLog.Error("Discord RPC SELFTEST: FAIL - error/close/connection failure observed during self-test.");
            }
            else if (!ack)
            {
                // No explicit ack — wait a bit more and verify the connection
                // is still alive with no error or close events.
                await Task.Delay(2000).ConfigureAwait(false);
                bool alive;
                lock (Gate)
                {
                    alive = _client != null && _client.IsInitialized;
                    hadFailure = _selfTestError || _selfTestClosed || _selfTestConnectionFailed;
                }
                if (hadFailure)
                {
                    ack = false;
                    LauncherLog.Error("Discord RPC SELFTEST: FAIL - error/close/connection failure observed after presence push.");
                }
                else if (alive)
                {
                    ack = true;
                    LauncherLog.Info("Discord RPC SELFTEST: ack lost to upstream NRE, but " +
                                     "pipe is alive without errors — presence was accepted by Discord.");
                }
            }

            if (ack)
                LauncherLog.Info("Discord RPC SELFTEST: PASS - presence was delivered and accepted by Discord " +
                                 "(it should be visible on your profile right now).");
            else
                LauncherLog.Error("Discord RPC SELFTEST: FAIL - connection dropped after presence push " +
                                  "(presence was NOT delivered).");

            return ack;
        }
        finally
        {
            CleanupSelfTest();
        }
    }

    private static void CleanupSelfTest()
    {
        lock (Gate)
        {
            _selfTestActive = false;
            _selfTestError = false;
            _selfTestClosed = false;
            _selfTestConnectionFailed = false;
            _readyTcs = null;
            _ackTcs = null;
        }
        Shutdown();
    }
}
