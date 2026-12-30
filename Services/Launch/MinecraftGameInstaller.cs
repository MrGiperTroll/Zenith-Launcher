using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CmlLib.Core;
using CmlLib.Core.FileExtractors;
using CmlLib.Core.Files;
using CmlLib.Core.Installers;
using CmlLib.Core.VersionLoader;

namespace ZenithLauncher.Services.Launch;

/// <summary>Keep CmlLib's version resolution and asset mappings, but publish only complete files.</summary>
internal sealed class MinecraftGameInstaller(HttpClient? client = null) : IGameInstaller
{
    // Different game versions share libraries, assets and resumable .part files.
    private static readonly SemaphoreSlim[] FileLocks = Enumerable.Range(0, 128)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal static MinecraftLauncher CreateLauncher(MinecraftPath path)
    {
        var offline = Preparation.Current?.Offline == true;
        var parameters = offline
            ? MinecraftLauncherParameters.CreateDefault(path, Preparation.LocalOnly)
            : MinecraftLauncherParameters.CreateDefault(path);
        if (offline) parameters.VersionLoader = new LocalJsonVersionLoader(path);
        parameters.GameInstaller = new MinecraftGameInstaller();
        // Zenith selects and installs Java independently, including explicit profile overrides.
        var extractors = parameters.FileExtractors!;
        foreach (var java in extractors.OfType<JavaFileExtractor>().ToArray())
            extractors.Remove(java);
        if (parameters.VersionLoader is MojangJsonVersionLoaderV2 loader)
            loader.UseLocalManifestWhenError = File.Exists(Path.Combine(path.Versions, "version_manifest_v2.json"));
        return new MinecraftLauncher(parameters);
    }

    public async ValueTask Install(IEnumerable<GameFile> gameFiles,
        IProgress<InstallerProgressChangedEventArgs>? fileProgress, IProgress<ByteProgress>? byteProgress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var groups = gameFiles.Where(f => !string.IsNullOrEmpty(f.Path) && !string.IsNullOrEmpty(f.Url))
            .GroupBy(f => Path.GetFullPath(f.Path!), StringComparer.OrdinalIgnoreCase).ToArray();
        var totalBytes = groups.Sum(g => Math.Max(0, g.First().Size));
        var job = Preparation.Current;
        job?.Start(groups.Length, totalBytes);
        long completedBytes = 0;
        int completed = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(groups, options, async (group, token) =>
        {
            var file = group.First();
            int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(group.Key);
            var gate = FileLocks[(uint)hash % FileLocks.Length];
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!IsComplete(file))
                {
                    if (job?.Offline == true) throw new FileNotFoundException(Path.GetFileName(group.Key));
                    fileProgress?.Report(new(groups.Length, Volatile.Read(ref completed), file.Name, InstallerEventType.Queued));
                    await ResilientDownloadService.DownloadGameFileAsync(
                        NormalizeUrl(file.Url!), group.Key, file.Hash, file.Size, token, client).ConfigureAwait(false);
                }

                // Legacy indexes can map one object hash to several distinct resource names.
                foreach (var entry in group)
                    await entry.ExecuteUpdateTask(token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
            job?.Done(file.Size, group.Key);
            var bytes = Interlocked.Add(ref completedBytes, Math.Max(0, file.Size));
            var count = Interlocked.Increment(ref completed);
            byteProgress?.Report(new(totalBytes, bytes));
            fileProgress?.Report(new(groups.Length, count, file.Name, InstallerEventType.Done));
        }).ConfigureAwait(false);
    }

    private static bool IsComplete(GameFile file)
    {
        var cached = new FileInfo(file.Path!);
        if (!cached.Exists || (file.Size > 0 && file.Size != cached.Length))
            return false;
        return string.IsNullOrWhiteSpace(file.Hash)
            ? cached.Length > 0 && (!cached.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                || ResilientDownloadService.IsReadableJar(cached.FullName))
            : ModLoaderInstaller.VerifyFileDigest(cached.FullName, file.Hash, "SHA1");
    }

    private static string NormalizeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        // Older Forge profiles reference the retired Maven base path.
        if (uri.Host == "files.minecraftforge.net" && uri.AbsolutePath.StartsWith("/maven/", StringComparison.Ordinal))
            return "https://maven.minecraftforge.net/" + uri.PathAndQuery["/maven/".Length..];
        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsDefaultPort)
            return new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri;
        return url;
    }
}
