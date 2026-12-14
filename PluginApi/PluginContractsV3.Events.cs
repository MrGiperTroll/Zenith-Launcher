using System.Text.Json;

namespace ZenithLauncher.PluginApi;

public sealed record PluginMessage(string Sender, string Topic, JsonElement Data);
public delegate Task<JsonElement> PluginRequestHandler(PluginMessage message, CancellationToken ct);

public interface IPluginEventBus
{
    IDisposable Subscribe(string topic, Func<PluginMessage, CancellationToken, Task> handler);
    IDisposable Export(string topic, PluginRequestHandler handler);
    Task PublishAsync(string topic, JsonElement data = default, CancellationToken ct = default);
    Task<JsonElement> RequestAsync(string topic, JsonElement data = default, CancellationToken ct = default);
}

public sealed record PluginCommand(string Id, string Owner, string? Hotkey);

public interface IPluginCommandRegistry
{
    IDisposable Register(string id, PluginRequestHandler handler, string? hotkey = null);
    IReadOnlyList<PluginCommand> List();
    Task<JsonElement> ExecuteAsync(string id, JsonElement data = default, CancellationToken ct = default);
}

public enum PluginOperationKind
{
    ProfileCreate, ProfileEdit, ProfileDelete, ProfileClone,
    ModInstall, ModUpdate, ModDelete, ModpackInstall, ModpackUpdate, ModpackDelete,
    AccountSwitch, ConfigSave, JavaSelect
}

/// <summary>Immutable target. Value is the operation-specific editable input described in the plugin guide.</summary>
public sealed record PluginOperation(PluginOperationKind Kind, string InstanceId, string Subject, string Value);

public sealed class BeforeOperationContext(PluginOperation operation)
{
    public PluginOperation Operation { get; } = operation;
    public string Value { get; set; } = operation.Value;
    public bool Cancel { get; set; }
    public string? CancelReason { get; set; }
}

public interface IPluginOperationHooks
{
    IDisposable Before(PluginOperationKind kind, Action<BeforeOperationContext> handler, int order = 100);
    IDisposable After(PluginOperationKind kind, Action<PluginOperation> handler, int order = 100);
}
