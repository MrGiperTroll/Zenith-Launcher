using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;
using ZenithLauncher.PluginApi;

namespace ZenithLauncher.Services.Plugins;

internal sealed class PluginExchange
{
    private enum Channel { Event, Request, Command }
    private sealed record Entry(PluginLifecycleScope Scope, Channel Channel, string Id, PluginRequestHandler Handler, KeyGesture? Gesture);
    private readonly List<Entry> _entries = [];
    private readonly AsyncLocal<int> _depth = new();

    private const int MaxHotkeysPerScope = 16;
    private static readonly TimeSpan MaxEventFanOutBudget = TimeSpan.FromSeconds(10);

    internal static bool IsReservedOsShortcut(KeyGesture gesture)
    {
        if ((gesture.KeyModifiers & KeyModifiers.Meta) != 0 || gesture.Key is Key.LWin or Key.RWin)
            return true;
        if (gesture is { Key: Key.F4, KeyModifiers: KeyModifiers.Alt })
            return true;
        if (gesture is { Key: Key.Tab, KeyModifiers: KeyModifiers.Alt })
            return true;
        if ((gesture.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == (KeyModifiers.Control | KeyModifiers.Alt) &&
            gesture.Key == Key.Delete)
            return true;
        return false;
    }

    internal static bool IsReservedNonFullTrustShortcut(KeyGesture gesture) =>
        IsReservedOsShortcut(gesture) ||
        (gesture.KeyModifiers == KeyModifiers.Control &&
         gesture.Key is Key.C or Key.V or Key.X or Key.A or Key.Z or Key.S);

    internal sealed class Endpoint : IPluginEventBus, IPluginCommandRegistry
    {
        private readonly PluginExchange hub;
        private readonly PluginLifecycleScope scope;
        private readonly bool isFullTrust;

        public Endpoint(PluginExchange hub, PluginLifecycleScope scope, bool isFullTrust = true)
        {
            this.hub = hub;
            this.scope = scope;
            this.isFullTrust = isFullTrust;
        }

        public IDisposable Subscribe(string topic, Func<PluginMessage, CancellationToken, Task> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            return hub.Add(new(scope, Channel.Event, topic, async (message, token) =>
            {
                await handler(message, token).ConfigureAwait(false);
                return default;
            }, null));
        }

        public IDisposable Export(string topic, PluginRequestHandler handler) => hub.Add(new(scope, Channel.Request, topic, handler, null));
        public Task PublishAsync(string topic, JsonElement data, CancellationToken ct) => hub.Send(scope, Channel.Event, topic, data, ct);
        public Task<JsonElement> RequestAsync(string topic, JsonElement data, CancellationToken ct) => hub.Send(scope, Channel.Request, topic, data, ct);
        public Task<JsonElement> ExecuteAsync(string id, JsonElement data, CancellationToken ct) => hub.Send(scope, Channel.Command, id, data, ct);

        public IDisposable Register(string id, PluginRequestHandler handler, string? hotkey)
        {
            var gesture = hotkey == null ? null : KeyGesture.Parse(hotkey);
            if (gesture != null && (!Enum.IsDefined(gesture.Key) || gesture.Key == Key.None ||
                (gesture.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0 ||
                (isFullTrust ? IsReservedOsShortcut(gesture) : IsReservedNonFullTrustShortcut(gesture))))
                throw new ArgumentException("Expected a non-reserved Ctrl, Alt or Meta shortcut.");
            return hub.Add(new(scope, Channel.Command, id, handler, gesture));
        }

        public IReadOnlyList<PluginCommand> List()
        {
            scope.LifetimeToken.ThrowIfCancellationRequested();
            lock (hub._entries) return hub._entries.Where(e => e.Channel == Channel.Command && !e.Scope.IsRolledBack)
                .Select(e => new PluginCommand(e.Id, e.Scope.PluginId, e.Gesture?.ToString())).ToArray();
        }
    }

    private IDisposable Add(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry.Handler);
        entry.Scope.LifetimeToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Length > 128 ||
            entry.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '/' or ':')))
            throw new ArgumentException("Invalid plugin identifier.");
        lock (_entries)
        {
            if (_entries.Count(e => e.Scope == entry.Scope) >= 256) throw new InvalidOperationException("Registration limit.");
            if (entry.Gesture != null && _entries.Count(e => e.Scope == entry.Scope && e.Gesture != null) >= MaxHotkeysPerScope)
                throw new InvalidOperationException("Shortcut registration limit.");
            if (entry.Channel != Channel.Event && _entries.Any(e => e.Channel == entry.Channel &&
                (e.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase) || entry.Gesture != null && e.Gesture?.Equals(entry.Gesture) == true)))
                throw new InvalidOperationException($"Already registered: {entry.Id} or shortcut.");
            _entries.Add(entry);
        }
        return entry.Scope.Track(() => { lock (_entries) _entries.RemoveAll(e => ReferenceEquals(entry, e)); });
    }

    private static JsonElement Copy(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Undefined) return JsonSerializer.SerializeToElement<object?>(null);
        if (Encoding.UTF8.GetByteCount(data.GetRawText()) > 65536) throw new ArgumentException("Message exceeds 64 KiB.");
        return data.Clone();
    }

    private async Task<JsonElement> Send(PluginLifecycleScope sender, Channel channel, string id, JsonElement data, CancellationToken token)
    {
        sender.LifetimeToken.ThrowIfCancellationRequested();
        token.ThrowIfCancellationRequested();
        if (_depth.Value >= 16) throw new InvalidOperationException("Nested message limit.");
        _depth.Value++;
        Entry[] snapshot;
        lock (_entries) snapshot = _entries.Where(e => e.Channel == channel && e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
        var message = new PluginMessage(sender.PluginId, id, Copy(data));
        using var fanOutCts = channel == Channel.Event
            ? CancellationTokenSource.CreateLinkedTokenSource(token, sender.LifetimeToken)
            : null;
        fanOutCts?.CancelAfter(MaxEventFanOutBudget);
        foreach (var entry in snapshot)
        {
            if (fanOutCts?.IsCancellationRequested == true)
            {
                if (!token.IsCancellationRequested && !sender.IsRolledBack)
                    LauncherLog.Warn($"[Plugin:{sender.PluginId}] Event {id}: fan-out budget exceeded.");
                break;
            }
            lock (_entries) if (entry.Scope.IsRolledBack || !_entries.Any(e => ReferenceEquals(entry, e))) continue;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                fanOutCts?.Token ?? token,
                sender.LifetimeToken,
                entry.Scope.LifetimeToken);
            linked.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                var lease = entry.Scope.TryEnter();
                if (lease == null) continue;
                var result = await InvokeLeased(entry, lease, message, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
                if (channel != Channel.Event) return Copy(result);
            }
            catch (Exception ex) when (channel == Channel.Event && !token.IsCancellationRequested && !sender.IsRolledBack)
            {
                LauncherLog.Warn($"[Plugin:{entry.Scope.PluginId}] Event {id}: {ex.Message}");
            }
        }
        if (channel != Channel.Event) throw new KeyNotFoundException(id);
        return default;
    }

    private static async Task<JsonElement> InvokeLeased(Entry entry, IDisposable lease, PluginMessage message, CancellationToken token)
    {
        using (lease)
            return await entry.Handler(message, token).ConfigureAwait(false);
    }

    internal bool TryHotkey(KeyEventArgs args)
    {
        Entry? entry;
        lock (_entries) entry = _entries.FirstOrDefault(e => !e.Scope.IsRolledBack && e.Gesture?.Matches(args) == true);
        if (entry == null) return false;
        _ = RunHotkey(entry);
        return true;
    }

    private static async Task RunHotkey(Entry entry)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(entry.Scope.LifetimeToken);
            linked.CancelAfter(TimeSpan.FromSeconds(5));
            var lease = entry.Scope.TryEnter();
            if (lease == null) return;
            await InvokeLeased(entry, lease, new("", entry.Id, Copy(default)), linked.Token).WaitAsync(linked.Token);
        }
        catch (Exception ex) { LauncherLog.Warn($"[Plugin:{entry.Scope.PluginId}] Shortcut {entry.Id}: {ex.Message}"); }
    }
}
