using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Catalog;

public interface ICatalogDownloadService
{
    Task<bool> DownloadAsync(IReadOnlyList<string> urls, string destination, string fileName, string? sha256,
        Action<string> status, CancellationToken token, int maxRounds = 2);
}

internal sealed class CatalogDownloadService : ICatalogDownloadService
{
    public Task<bool> DownloadAsync(IReadOnlyList<string> urls, string destination, string fileName, string? sha256,
        Action<string> status, CancellationToken token, int maxRounds = 2) =>
        CatalogDownloadHelper.StreamDownloadAsync(urls, destination, fileName, sha256, status, token, maxRounds);
}

internal static class ProviderInstall
{
    internal static async Task<ModrinthProjectVersion> ResolveAsync(ContentProviders providers, CatalogHit project,
        string? versionId, string? game, string? loader, CancellationToken token)
    {
        var versions = await providers.VersionsAsync(project, token);
        var loaders = CatalogMergeHelper.MapLoaders(loader);
        return versions.FirstOrDefault(v => (versionId == null || v.Id == versionId) &&
            (string.IsNullOrWhiteSpace(game) || game == "All versions" || v.GameVersions.Length == 0 ||
                v.GameVersions.Contains(game, StringComparer.OrdinalIgnoreCase)) &&
            (loaders.Length == 0 || v.Loaders.Length == 0 || v.Loaders.Intersect(loaders, StringComparer.OrdinalIgnoreCase).Any()))
            ?? throw new InvalidOperationException(string.Format(L10n.T("mp_no_compat_ver"), project.Title));
    }

    internal static async Task<ModrinthVersionDownload> ModAsync(ContentProviders providers, ICatalogDownloadService downloads,
        CatalogHit project, InstanceModel target, string? versionId, Action<string> status, CancellationToken token)
    {
        using var linked = providers.Link(project, token);
        var version = await ResolveAsync(providers, project, versionId, target.Version, target.LoaderType, linked.Token);
        var file = version.Files.Single();
        var selected = new ModrinthVersionDownload
        {
            Id = version.Id, VersionNumber = version.VersionNumber, FileName = file.Filename, FileUrl = file.Url,
            Sha256 = file.Sha256, GameVersions = version.GameVersions, Loaders = version.Loaders
        };
        var (result, _, message) = await CatalogInstallCoordinator.InstallModGraphCoreAsync(project, target, selected,
            null, status, linked.Token, downloadOverride: (_, path, ct) =>
                downloads.DownloadAsync([file.Url], path, file.Filename, file.Sha256, status, ct));
        if (result.Status == ModInstallStatus.Cancelled) throw new OperationCanceledException();
        if (result.Status != ModInstallStatus.Installed) throw new InvalidOperationException(message);
        return result.Published ?? selected;
    }
}
