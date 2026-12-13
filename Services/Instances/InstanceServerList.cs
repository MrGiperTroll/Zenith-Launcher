using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Instances;

internal static class InstanceServerList
{
    public static string FilePath(string root) => Path.Combine(root, "servers.dat");

    public static void Read(string root, Action<InstanceFileEntry> add, Action<Action> post)
    {
        var file = FilePath(root);
        if (!File.Exists(file)) return;

        try
        {
            foreach (var s in ServersDatService.Read(file))
            {
                var entry = new InstanceFileEntry
                {
                    Name = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    FullPath = file,
                    IsDirectory = false,
                    IsEnabled = true,
                    Kind = InstanceFileKind.Server,
                    Title = string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name,
                    Subtitle = s.Ip,
                    Meta = s.HideAddress ? "hidden address" : (s.AcceptTextures ? "accepts resource packs" : ""),
                    Description = s.Motd
                };
                if (!string.IsNullOrWhiteSpace(s.Ip)) entry.Subtitle = s.Ip;
                entry.SetPreview(s.IconBytes, 64);
                add(entry);
                PingServerEntry(entry, s.Ip, post);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to read servers.dat", ex);
        }
    }

    /// <summary>Queries the server for its real name / MOTD / player count and patches the card asynchronously.</summary>
    private static void PingServerEntry(InstanceFileEntry entry, string host, Action<Action> post)
    {
        _ = Task.Run(async () =>
        {
            var result = await MinecraftServerPinger.PingAsync(host);
            if (result == null) return;

            var lines = (result.Motd ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var title = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));

            void Apply()
            {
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
            catch { Apply(); }
        });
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
                    (string.Equals(s.Name ?? "", expectedName, StringComparison.Ordinal) ||
                     string.Equals(string.IsNullOrWhiteSpace(s.Name) ? (s.Ip ?? "") : s.Name, expectedName, StringComparison.Ordinal)));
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
