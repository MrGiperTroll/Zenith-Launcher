using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Launch;

// Each launch owns its own counters, including parallel asset workers and nested loader installers.
internal sealed class Preparation(bool offline, Action<TransferState> report) : IDisposable
{
    private static readonly AsyncLocal<Preparation?> Slot = new();
    private readonly Preparation? _parent = Slot.Value;
    internal static Preparation? Current => Slot.Value;
    internal bool Offline { get; private set; } = offline;

    internal async Task DetectOfflineAsync(InstanceModel instance, CancellationToken ct, HttpClient? client = null)
    {
        if (Offline) return;
        if (client == null && !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        {
            Offline = true;
            return;
        }
        // Only probe when a local installation can be used. A connected router can have no uplink.
        if (!File.Exists(RecordPath(instance))) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head,
                "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");
            using var response = await (client ?? LaunchService.SharedHttp).SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode >= 500 || (int)response.StatusCode is 408 or 429) Offline = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            Offline = true;
            LauncherLog.Info($"Using local installation: {ex.Message}");
        }
    }
    internal bool UseRecordedInstallation(InstanceModel instance)
    {
        if (Offline || !File.Exists(RecordPath(instance))) return false;
        var id = LocalTarget(instance);
        if (!File.Exists(Path.Combine(ZenithPaths.AppDataDir, "versions", id, id + ".json"))) return false;
        Offline = true;
        return true;
    }

    internal Preparation Enter() { Slot.Value = this; return this; }
    public void Dispose() => Slot.Value = _parent;

    private readonly Stopwatch _clock = new();
    private long _received, _next, _pending, _sent;
    private readonly Dictionary<string, long> _transferred = new(StringComparer.OrdinalIgnoreCase);
    private int _finished, _total;
    private string _file = "";
    private readonly object _gate = new();

    internal void Start(int count, long bytes)
    {
        lock (_gate)
        {
            _total = count;
            _finished = 0;
            _received = _next = _sent = 0;
            _pending = bytes;
            _transferred.Clear();
            _clock.Restart();
            _file = "";
            Publish();
        }
    }

    internal void Receiving(string name, int bytes, long transferred = 0)
    {
        lock (_gate)
        {
            if (_total <= 0 || _finished >= _total) return;
            _file = Path.GetFileName(name);
            _received += bytes;
            if (_pending > 0)
            {
                _sent += transferred - _transferred.GetValueOrDefault(name);
                _transferred[name] = transferred;
            }
            Publish();
        }
    }

    internal void Done(long size, string? path = null)
    {
        lock (_gate)
        {
            _finished++;
            _pending -= Math.Max(0, size);
            if (path != null && _transferred.Remove(path, out var transferred)) _sent -= transferred;
            Publish();
        }
    }

    internal long RemainingBytes { get { lock (_gate) return Math.Max(0, _pending - _sent); } }

    private void Publish()
    {
        var elapsed = _clock.ElapsedMilliseconds;
        if (elapsed < _next && _finished < _total) return;
        _next = elapsed + 180;
        var speed = _received * 1000d / Math.Max(1, elapsed);
        report(new(_file, _finished, _total, speed, speed > 0 ? RemainingBytes / speed : 0));
    }

    internal static string RecordPath(InstanceModel instance)
    {
        LaunchService.ValidateSafeInstanceId(instance.Id);
        return Path.Combine(ZenithPaths.AppDataDir, "prepared", instance.Id + ".txt");
    }

    internal static void Remember(InstanceModel instance, string target)
    {
        try
        {
            var path = RecordPath(instance);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFileWriter.WriteAllText(path, string.Join("\n", instance.Version, instance.LoaderType, instance.LoaderVersion, target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Warn($"Could not remember loader version: {ex.Message}");
        }
    }

    internal static string LocalTarget(InstanceModel instance)
    {
        var game = instance.Version;
        ModLoaderInstaller.ValidateArtifactToken(game, "version");
        var loader = instance.LoaderType.ToLowerInvariant();
        if (loader == "vanilla") return game;
        var path = RecordPath(instance);
        if (new FileInfo(path) is { Exists: true, Length: < 2048 })
        {
            var parts = File.ReadAllLines(path);
            if (parts.Length == 4 && parts[0] == game && parts[1] == instance.LoaderType &&
                parts[2] == (instance.LoaderVersion ?? ""))
            {
                ModLoaderInstaller.ValidateArtifactToken(parts[3], "loader");
                return parts[3];
            }
        }
        var build = instance.LoaderVersion;
        if (!string.IsNullOrWhiteSpace(build) && build != "Latest (Auto)")
        {
            ModLoaderInstaller.ValidateArtifactToken(build, "loader");
            if (loader is "fabric" or "quilt") return $"{loader}-loader-{build}-{game}";
            if (loader == "forge" && ModLoaderInstaller.FindExistingForgeVersionId(ZenithPaths.AppDataDir, game, build) is { } id)
                return id;
            if (loader == "optifine") return $"{game}-OptiFine_{build}";
            if (loader == "neoforge") return game == "1.20.1"
                ? $"1.20.1-forge-{build.Replace("1.20.1-", "")}" : $"neoforge-{build}";
        }
        throw new FileNotFoundException($"{instance.LoaderType} {game} {build}");
    }

    internal static readonly HttpClient LocalOnly = new(new LocalHandler());
    private sealed class LocalHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new FileNotFoundException(request.RequestUri?.AbsolutePath));
    }
}

internal readonly record struct TransferState(string File, int Done, int Total, double BytesPerSecond, double Seconds);
