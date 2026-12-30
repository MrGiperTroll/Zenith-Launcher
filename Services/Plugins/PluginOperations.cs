using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using static ZenithLauncher.PluginApi.PluginOperationKind;

namespace ZenithLauncher.Services.Plugins;

internal sealed class PluginOperations
{
    private readonly TimeProvider _clock;
    public PluginOperations() : this(TimeProvider.System) { }
    internal PluginOperations(TimeProvider clock) => _clock = clock;

    private sealed record Hook(PluginLifecycleScope Owner, PluginOperationKind Kind, int Order,
        Action<BeforeOperationContext>? Before, Action<PluginOperation>? After);
    private readonly List<Hook> _hooks = [];
    private static readonly TimeSpan MaxDispatchDuration = TimeSpan.FromSeconds(2);
    private const int MaxCancelReasonLength = 256;

    internal sealed class Scoped(PluginOperations owner, PluginLifecycleScope scope) : IPluginOperationHooks
    {
        public IDisposable Before(PluginOperationKind kind, Action<BeforeOperationContext> handler, int order) =>
            owner.Add(new(scope, kind, order, handler ?? throw new ArgumentNullException(nameof(handler)), null));
        public IDisposable After(PluginOperationKind kind, Action<PluginOperation> handler, int order) =>
            owner.Add(new(scope, kind, order, null, handler ?? throw new ArgumentNullException(nameof(handler))));
    }

    private IDisposable Add(Hook hook)
    {
        hook.Owner.LifetimeToken.ThrowIfCancellationRequested();
        lock (_hooks)
        {
            if (_hooks.Count(h => h.Owner == hook.Owner) >= 128) throw new InvalidOperationException("Hook limit.");
            _hooks.Add(hook);
        }
        return hook.Owner.Track(() => { lock (_hooks) _hooks.RemoveAll(h => ReferenceEquals(h, hook)); });
    }

    internal PluginOperation Begin(PluginOperationKind kind, string instanceId = "", string subject = "", string value = "") =>
        Dispatch(new(kind, instanceId, subject, value), true);

    internal void Complete(PluginOperation? operation)
    {
        if (operation != null) Dispatch(operation, false);
    }

    [ThreadStatic] private static HashSet<PluginOperationKind>? _dispatching;

    private PluginOperation Dispatch(PluginOperation operation, bool before)
    {
        Hook[] snapshot;
        lock (_hooks)
        {
            if (_hooks.Count == 0) return operation;
            snapshot = _hooks.Where(h => h.Kind == operation.Kind && (h.Before != null) == before).OrderBy(h => h.Order).ToArray();
        }
        if (!(_dispatching ??= []).Add(operation.Kind))
            throw new InvalidOperationException($"Recursive {operation.Kind}");
        try
        {
            var started = _clock.GetTimestamp();
            foreach (var hook in snapshot)
            {
                if (_clock.GetElapsedTime(started) >= MaxDispatchDuration)
                {
                    LauncherLog.Warn($"[Plugins] {operation.Kind} hook budget ({MaxDispatchDuration.TotalSeconds:0.#}s) exceeded; skipping remaining hooks.");
                    break;
                }
                lock (_hooks) if (hook.Owner.IsRolledBack || !_hooks.Any(h => ReferenceEquals(h, hook))) continue;
                using var lease = hook.Owner.TryEnter();
                if (lease == null) continue;
                var context = new BeforeOperationContext(operation);
                try
                {
                    if (before) hook.Before!(context);
                    else hook.After!(operation);
                }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"[Plugin:{hook.Owner.PluginId}] {operation.Kind}: {ex.Message}");
                    continue;
                }
                if (hook.Owner.IsRolledBack || !before) continue;
                if (context.Cancel) throw new OperationCanceledException(SanitizeCancelReason(context.CancelReason));
                if (context.Value != operation.Value && Valid(operation, context.Value))
                    operation = operation with { Value = context.Value };
            }
            return operation;
        }
        finally { _dispatching.Remove(operation.Kind); }
    }

    private static string? SanitizeCancelReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;

        var cleaned = new string(reason.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0)
            return null;
        return cleaned.Length <= MaxCancelReasonLength ? cleaned : cleaned[..MaxCancelReasonLength];
    }

    private static bool Valid(PluginOperation op, string? value)
    {
        if (value == null || value.Length > 1024 || value.Any(char.IsControl)) return false;
        return op.Kind switch
        {
            ProfileDelete or ModpackDelete or ModDelete => value is "delete" or "backup",
            ModInstall or ModUpdate => value.Length <= 200 && value.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(value) == value && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0,
            ConfigSave => value is "English" or "Українська" or "Русский" or "Türkçe" or "Deutsch" or "Français" or "Auto",
            JavaSelect => int.TryParse(value, out var major) && major is 8 or 11 or 16 or 17 or 21 or 25,
            ProfileEdit when op.Subject == "group" => value.Length <= 128,
            _ => !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && value.TrimEnd('.', ' ').Length != 0
        };
    }

    internal static PluginOperations? For(IInstanceService service) =>
        (PluginServiceRegistry.Original(service) as InstanceService)?.Operations;

    internal static PluginOperation? BeginMod(InstanceModel instance, string project, string name, bool update = false)
    {
        if (instance.Operations == null) return null;
        var folder = Path.Combine(instance.Path, "mods");
        update |= File.Exists(Path.Combine(folder, name)) || File.Exists(Path.Combine(folder, name + ".disabled"));
        var op = instance.Operations.Begin(update ? ModUpdate : ModInstall, instance.Id, project, name);
        if (op.Value != name && (File.Exists(Path.Combine(folder, op.Value)) || File.Exists(Path.Combine(folder, op.Value + ".disabled"))))
            throw new IOException(op.Value);
        return op;
    }

    internal static void BackupIfRequested(PluginOperation? op, string root, string path)
    {
        if (op?.Value != "backup") return;
        var backup = Directory.CreateDirectory(Path.Combine(root, ".zenith_backups", "mods"));
        File.Copy(path, Path.Combine(backup.FullName, $"{Guid.NewGuid():N}-{Path.GetFileName(path)}"));
    }
}
