using System.Reflection;

namespace ZenithLauncher.PluginApi;

public sealed record PluginServiceCall(Type ServiceType, MethodInfo Method, object?[] Arguments);

/// <summary>Return the declared result, including the original Task type for asynchronous calls.</summary>
public delegate object? PluginServiceInterceptor(PluginServiceCall call, Func<object?> next);

public interface IPluginServiceMiddleware
{
    IDisposable Intercept<T>(PluginServiceInterceptor interceptor, int priority = 0) where T : class;
}

public interface IPluginContentRegistry
{
    IDisposable RegisterProvider(IPluginContentProvider provider);
}

public interface IPluginContentProvider
{
    string Id { get; }
    string DisplayName { get; }
    Task<PluginContentPage> SearchAsync(PluginContentQuery query, CancellationToken ct);
    Task<IReadOnlyList<PluginContentVersion>> GetVersionsAsync(string projectId, CancellationToken ct);
}

public sealed record PluginContentQuery(string Text, string ProjectType, string Sort, string GameVersion,
    IReadOnlyList<string> Versions, IReadOnlyList<string> Loaders, string Category, int Offset, int Limit);

public sealed record PluginContentPage(IReadOnlyList<PluginContentProject> Projects, int Total);

public sealed record PluginContentProject(string Id, string Title, string Author, string Description,
    IReadOnlyList<string> GameVersions, IReadOnlyList<string> Loaders, long Downloads = 0,
    DateTime Updated = default, string IconUrl = "", string ProjectUrl = "");

public sealed record PluginContentVersion(string Id, string Version, string FileName, string DownloadUrl,
    IReadOnlyList<string> GameVersions, IReadOnlyList<string> Loaders, string? Sha256 = null,
    DateTime Published = default, string Changelog = "");
