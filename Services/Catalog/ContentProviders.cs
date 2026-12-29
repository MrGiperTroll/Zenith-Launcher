using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Services.Catalog;

internal sealed class ContentProviders
{
    private sealed record Entry(IPluginContentProvider Provider, string Name, long Generation, CancellationTokenSource Lifetime, PluginLifecycleScope Scope);
    private readonly ConcurrentDictionary<string, Entry> _providers = new(StringComparer.OrdinalIgnoreCase);
    private long _generation;
    internal event Action? Changed;
    internal (string Id, string Name)[] Sources => _providers.OrderBy(p => p.Value.Generation)
        .Select(p => (p.Key, p.Value.Name)).ToArray();

    internal IPluginContentRegistry For(PluginLifecycleScope scope) => new Scoped(this, scope);

    private sealed class Scoped(ContentProviders owner, PluginLifecycleScope scope) : IPluginContentRegistry
    {
        public IDisposable RegisterProvider(IPluginContentProvider provider)
        {
            scope.LifetimeToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(provider);
            var id = provider.Id.ToLowerInvariant();
            var name = provider.DisplayName;
            if (id is "modrinth" or "curseforge" or "all" or "both" or "auto" || id.Length is 0 or > 64 ||
                id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.') || string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Invalid content provider ID or name.", nameof(provider));
            var lifetime = new CancellationTokenSource();
            var entry = new Entry(provider, name, Interlocked.Increment(ref owner._generation), lifetime, scope);
            if (!owner._providers.TryAdd(id, entry))
            {
                lifetime.Dispose();
                throw new InvalidOperationException($"Provider '{id}' already exists.");
            }
            var handle = scope.Track(() =>
            {
                owner._providers.TryRemove(id, out _);
                try { lifetime.Cancel(); }
                finally
                {
                    lifetime.Dispose();
                    PluginUiDispatch.Run(() => owner.Changed?.Invoke());
                }
            });
            PluginUiDispatch.Run(() => owner.Changed?.Invoke());
            return handle;
        }
    }

    internal bool Active(CatalogOrigin origin) => _providers.TryGetValue(origin.ProviderId, out var entry) &&
        entry.Generation == origin.Generation && !entry.Lifetime.IsCancellationRequested && !entry.Scope.IsRolledBack;

    internal CancellationTokenSource Link(CatalogHit hit, CancellationToken token)
    {
        if (hit.Origin is not { } origin || !_providers.TryGetValue(origin.ProviderId, out var entry) ||
            entry.Generation != origin.Generation) throw new OperationCanceledException();
        return CancellationTokenSource.CreateLinkedTokenSource(entry.Lifetime.Token, token, entry.Scope.LifetimeToken);
    }

    internal async Task<CatalogPage?> SearchAsync(string id, PluginContentQuery query, CancellationToken token)
    {
        if (!_providers.TryGetValue(id, out var entry)) return new([], 0, 0);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(entry.Lifetime.Token, token, entry.Scope.LifetimeToken);
            linked.Token.ThrowIfCancellationRequested();
            var lease = entry.Scope.TryEnter() ?? throw new OperationCanceledException();
            var page = await InvokeLeased(lease, () => entry.Provider.SearchAsync(query, linked.Token)).WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            var hits = page.Projects.Where(p => !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Title))
                .Select(p => new CatalogHit
                {
                    Source = ContentSource.Plugin, ProjectType = query.ProjectType,
                    Origin = new(id, entry.Name, p.Id, HttpUrl(p.ProjectUrl), entry.Generation),
                    // Registry, download and icon keys must be filename-safe and independent of provider reloads.
                    ProjectId = "ext-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + "\0" + p.Id))),
                    Title = p.Title, Author = p.Author, Description = p.Description, IconUrl = HttpUrl(p.IconUrl),
                    GameVersions = p.GameVersions.ToArray(), Loaders = p.Loaders.ToArray(), Downloads = p.Downloads, Updated = p.Updated
                }).ToArray();
            return new(hits, page.Projects.Count, page.Total);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            LauncherLog.Warn($"[Catalog:{id}] Search failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<T> InvokeLeased<T>(IDisposable lease, Func<Task<T>> invoke)
    {
        using (lease) return await invoke().ConfigureAwait(false);
    }

    private static string HttpUrl(string url) =>
        NetworkUrlSafety.IsSafePublicHttpsUrl(url, out var uri, allowLoopback: false) && uri != null
            ? uri.AbsoluteUri
            : "";

    internal async Task<List<ModrinthProjectVersion>> VersionsAsync(CatalogHit hit, CancellationToken token)
    {
        using var linked = Link(hit, token);
        var origin = hit.Origin!;
        if (!_providers.TryGetValue(origin.ProviderId, out var entry) || entry.Generation != origin.Generation)
            throw new OperationCanceledException();
        linked.Token.ThrowIfCancellationRequested();
        var lease = entry.Scope.TryEnter() ?? throw new OperationCanceledException();
        var versions = await InvokeLeased(lease, () => entry.Provider.GetVersionsAsync(origin.ProjectId, linked.Token)).WaitAsync(linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        return versions.Where(v => !string.IsNullOrWhiteSpace(v.Id) && HttpUrl(v.DownloadUrl).Length > 0 &&
            !string.IsNullOrWhiteSpace(v.FileName) && Path.GetFileName(v.FileName) == v.FileName &&
            v.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            (hit.ProjectType == "mod" ? v.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                : Path.GetExtension(v.FileName).ToLowerInvariant() is ".mrpack" or ".zip") &&
            (v.Sha256 == null || v.Sha256.Length == 64 && v.Sha256.All(char.IsAsciiHexDigit)))
            .OrderByDescending(v => v.Published).Select(v => new ModrinthProjectVersion
            {
                Id = v.Id, Name = v.Version, VersionNumber = v.Version, ProjectId = hit.ProjectId, AuthorName = hit.Author,
                GameVersions = v.GameVersions.ToArray(), Loaders = v.Loaders.ToArray(), DatePublished = v.Published,
                Changelog = v.Changelog,
                Files = [new() { Filename = v.FileName, Url = v.DownloadUrl, Sha256 = v.Sha256, IsPrimary = true }]
            }).ToList();
    }
}
