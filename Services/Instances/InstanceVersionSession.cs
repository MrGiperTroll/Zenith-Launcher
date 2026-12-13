using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Services.Instances;

internal readonly record struct VersionTarget(string Version, string Loader, string Build)
{
    public static VersionTarget From(string? version, string? loader, string? build) => new(
        version?.Trim() ?? string.Empty,
        string.IsNullOrWhiteSpace(loader) ? "Vanilla" : loader.Trim(),
        build?.Trim() ?? string.Empty);

    public bool HasJavaMismatch(string currentVersion, string? customPath) =>
        !string.IsNullOrWhiteSpace(customPath) && Version.Length != 0 &&
        JavaVersionHelper.InferRequiredJavaMajor(currentVersion) != JavaVersionHelper.InferRequiredJavaMajor(Version);

    public bool CanChange(InstanceModel current, bool loading)
    {
        var vanilla = Loader.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);
        if (Version.Length == 0 || (!vanilla && (loading || Build.Length == 0))) return false;
        var previous = From(current.Version, current.LoaderType, current.LoaderVersion);
        var comparer = StringComparer.OrdinalIgnoreCase;
        return !comparer.Equals(Version, previous.Version) || !comparer.Equals(Loader, previous.Loader)
            || (!vanilla && !comparer.Equals(Build, previous.Build));
    }
}

internal sealed class InstanceVersionSession(InstanceModel instance, IInstanceService instances) : IDisposable
{
    private readonly List<CachedVersionEntry> _allChangeVersions = new();
    private CancellationTokenSource? _versionChangeLoaderCts;
    private CancellationTokenSource? _versionChangeAuditCts;

    public string ModsDirectory => Path.Combine(instance.Path ?? string.Empty, "mods");

    public async Task LoadAsync(Func<CancellationToken, Task<List<CachedVersionEntry>>>? load, CancellationToken token)
    {
        var versions = await (load ?? MinecraftVersionCatalogHelper.LoadVersionsAsync)(token);
        _allChangeVersions.Clear();
        _allChangeVersions.AddRange(versions);
    }

    public (List<string> Versions, string? Match) Filter(string? preferredVersion, string selected,
        bool snapshots, string search)
    {
        var desired = !string.IsNullOrWhiteSpace(preferredVersion)
            ? preferredVersion.Trim()
            : (!string.IsNullOrWhiteSpace(selected)
                ? selected.Trim()
                : instance.Version?.Trim() ?? string.Empty);

        var filtered = MinecraftVersionCatalogHelper.FilterVersions(
            _allChangeVersions,
            snapshots,
            search,
            alwaysIncludeVersion: string.IsNullOrWhiteSpace(search) ? desired : null);

        var match = filtered.FirstOrDefault(v => string.Equals(v, desired, StringComparison.OrdinalIgnoreCase));
        return (filtered, match);
    }

    public CancellationToken BeginLoaderQuery(CancellationToken token) =>
        ReplaceCts(ref _versionChangeLoaderCts, token).Token;

    public bool IsCurrent(CancellationToken token) => _versionChangeLoaderCts?.Token == token;

    public async Task<(List<string> Builds, string Preferred)> GetBuildsAsync(string mcVersion, string loader,
        Func<string, string, Task<List<string>>> provider, CancellationToken token)
    {
        var builds = await provider(mcVersion, loader);
        token.ThrowIfCancellationRequested();
        var preferred = string.Equals(instance.LoaderType, loader, StringComparison.OrdinalIgnoreCase)
            && string.Equals(instance.Version, mcVersion, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(instance.LoaderVersion)
            && builds.Contains(instance.LoaderVersion, StringComparer.OrdinalIgnoreCase)
                ? builds.First(b => string.Equals(b, instance.LoaderVersion, StringComparison.OrdinalIgnoreCase))
                : builds.FirstOrDefault() ?? string.Empty;
        return (builds, preferred);
    }

    public CancellationToken BeginAudit(CancellationToken token) =>
        ReplaceCts(ref _versionChangeAuditCts, token).Token;

    public Task<(int Total, IReadOnlyList<string> Paths)> AuditAsync(VersionTarget target, CancellationToken token)
    {
        var directory = ModsDirectory;
        return Task.Run(() => InstanceVersionMigrationService.EvaluateModCompatibility(
            directory, target.Version, target.Loader, token), token);
    }

    public Task<InstanceVersionChangeResult> ApplyAsync(VersionTarget target, bool migrate, bool disable,
        bool clone, ContentUpdateService updates, Action suppress, Action resume, CancellationToken token)
    {
        var migration = new InstanceVersionMigrationService(instances, updates);
        var request = new InstanceVersionChangeRequest(instance, target.Version, target.Loader, target.Build,
            migrate, disable, clone);
        return migration.ApplyAsync(request, beginSuppressWatcher: suppress, endSuppressWatcher: resume,
            cancellationToken: token);
    }

    private static CancellationTokenSource ReplaceCts(ref CancellationTokenSource? slot, CancellationToken externalToken)
    {
        var previous = slot;
        if (previous != null)
        {
            try
            {
                previous.Cancel();
                previous.Dispose();
            }
            catch (ObjectDisposedException) { }
        }

        var next = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        slot = next;
        return next;
    }

    public void Cancel()
    {
        DisposeCts(ref _versionChangeLoaderCts);
        DisposeCts(ref _versionChangeAuditCts);
    }

    private static void DisposeCts(ref CancellationTokenSource? slot)
    {
        var current = slot;
        slot = null;
        if (current == null)
            return;

        try
        {
            current.Cancel();
            current.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    public void Dispose() => Cancel();
}
