using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal static class InstanceServerList
{
    private const int MaxConcurrentPings = 4;
    private static readonly SemaphoreSlim PingGate = new(MaxConcurrentPings);

    public static string FilePath(string root) => Path.Combine(root, "servers.dat");

    public static void Read(string root, Action<InstanceFileEntry> add, Action<Action> post, CancellationToken ct = default,
        string? gameVersion = null)
    {
        var file = FilePath(root);
        if (!File.Exists(file)) return;

        try
        {
            foreach (var s in ServersDatService.Read(file))
            {
                if (ct.IsCancellationRequested) return;
                var displayName = ServerText.StripColorCodes(s.Name);
                var label = string.IsNullOrWhiteSpace(displayName) ? s.Ip : displayName;
                var entry = new InstanceFileEntry
                {
                    Name = label,
                    FullPath = file,
                    IsDirectory = false,
                    IsEnabled = true,
                    Kind = InstanceFileKind.Server,
                    Title = label,
                    Subtitle = s.Ip,
                    Meta = s.HideAddress ? "hidden address" : (s.AcceptTextures == true ? "accepts resource packs" : ""),
                    Description = ServerText.StripColorCodes(s.Motd).Trim()
                };
                if (!string.IsNullOrWhiteSpace(s.Ip)) entry.Subtitle = s.Ip;
                entry.SetPreview(s.IconBytes, 64);
                add(entry);
                PingServerEntry(entry, s.Ip, gameVersion, post, ct);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read servers.dat", ex);
        }
    }

    /// <summary>Queries the server for its real name / MOTD / player count and patches the card asynchronously.</summary>
    private static void PingServerEntry(InstanceFileEntry entry, string host, string? gameVersion, Action<Action> post, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                await PingGate.WaitAsync(ct).ConfigureAwait(false);
                acquired = true;
                if (ct.IsCancellationRequested) return;

                var result = await MinecraftServerPinger.PingProfileAsync(host, gameVersion, ct).ConfigureAwait(false);
                if (result == null || ct.IsCancellationRequested) return;

                var lines = (result.Motd ?? "")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var title = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

                void Apply()
                {
                    if (ct.IsCancellationRequested) return;
                    if (!string.IsNullOrWhiteSpace(title)) entry.Title = title;
                    if (lines.Length > 1) entry.Description = string.Join('\n', lines.Skip(1));
                    if (result.Online > 0 || result.Max > 0)
                        entry.Meta = result.LatencyMs > 0
                            ? $"{result.Online}/{result.Max} online • {result.LatencyMs} ms"
                            : $"{result.Online}/{result.Max} online";
                    if (!entry.HasPreview && result.IconBytes is { Length: > 0 })
                        entry.SetPreview(result.IconBytes, 64);
                }

                try { post(Apply); }
                catch (Exception ex) { LauncherLog.Warn($"Skipped server ping UI update for '{host}': {ex.Message}"); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Caller cancelled pending server pings.
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Server ping failed for '{host}': {ex.Message}");
            }
            finally
            {
                if (acquired) PingGate.Release();
            }
        }, ct);
    }

    public static void Remove(string root, InstanceFileEntry server)
    {
        var file = FilePath(root);
        if (File.Exists(file))
        {
            try
            {
                var existing = ServersDatService.Read(file);
                var expectedIp = server.Subtitle ?? "";
                var expectedName = !string.IsNullOrWhiteSpace(server.Name) ? server.Name : (server.Title ?? "");
                var targetIndex = existing.FindIndex(s =>
                    string.Equals(s.Ip ?? "", expectedIp, StringComparison.Ordinal) &&
                    string.Equals(s.Name ?? "", expectedName, StringComparison.Ordinal));
                if (targetIndex < 0)
                {
                    targetIndex = existing.FindIndex(s =>
                        string.Equals(s.Ip ?? "", expectedIp, StringComparison.Ordinal) &&
                        string.Equals(
                            string.IsNullOrWhiteSpace(ServerText.StripColorCodes(s.Name ?? ""))
                                ? (s.Ip ?? "")
                                : ServerText.StripColorCodes(s.Name ?? ""),
                            expectedName,
                            StringComparison.Ordinal));
                }
                if (targetIndex >= 0)
                {
                    existing.RemoveAt(targetIndex);
                    ServersDatService.Write(file, existing);
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Failed to delete server from servers.dat", ex);
            }
        }
    }

    public static bool TryAdd(string root, string serverName, string address)
    {
        var name = string.IsNullOrWhiteSpace(serverName) ? address.Trim() : serverName.Trim();
        var ip = address.Trim();

        var file = FilePath(root);
        try
        {
            var list = ServersDatService.Read(file);
            list.Add(new ServerEntry { Name = name, Ip = ip });
            ServersDatService.Write(file, list);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to add server to servers.dat", ex);
            return false;
        }
        return true;
    }
}
