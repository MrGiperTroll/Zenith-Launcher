using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

public sealed class ServerStatusResult
{
    public string Motd { get; set; } = "";
    public string Version { get; set; } = "";
    public int Online { get; set; }
    public int Max { get; set; }
    public byte[]? IconBytes { get; set; }
    public long LatencyMs { get; set; }
}

/// <summary>Queries a Minecraft Java server via the Server List Ping / status protocol (handshake + status request).</summary>
public static class MinecraftServerPinger
{
    private const int DefaultPort = 25565;
    private const int MaxPayload = 64 * 1024;

    internal static (string Host, int Port) ParseHostPort(string hostPort)
    {
        var trimmed = hostPort?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return (string.Empty, DefaultPort);

        if (trimmed[0] == '[')
        {
            var closeIdx = trimmed.IndexOf(']');
            if (closeIdx <= 1)
                return (string.Empty, DefaultPort);

            var ipv6Host = trimmed[1..closeIdx].Trim();
            var remainder = trimmed[(closeIdx + 1)..];
            if (remainder.Length == 0)
                return (ipv6Host, DefaultPort);

            if (remainder[0] == ':' &&
                int.TryParse(remainder[1..], out var v6Port) &&
                v6Port > 0 && v6Port < 65536)
            {
                return (ipv6Host, v6Port);
            }

            return (string.Empty, DefaultPort);
        }

        if (trimmed.Count(c => c == ':') > 1)
            return (trimmed, DefaultPort);

        var host = trimmed;
        var port = DefaultPort;
        var idx = trimmed.LastIndexOf(':');
        if (idx > 0 && int.TryParse(trimmed[(idx + 1)..], out var p) && p > 0 && p < 65536)
        {
            host = trimmed[..idx];
            port = p;
        }
        return (host.Trim(), port);
    }

    public static async Task<ServerStatusResult?> PingAsync(string hostPort, int timeoutMs = 4000)
    {
        var (host, port) = ParseHostPort(hostPort);
        if (string.IsNullOrWhiteSpace(host)) return null;

        var effectiveTimeoutMs = Math.Clamp(timeoutMs <= 0 ? 4000 : timeoutMs, 100, 30000);
        using var cts = new CancellationTokenSource(effectiveTimeoutMs);
        var ct = cts.Token;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            if (!client.Connected) return null;

            await using var stream = client.GetStream();

            // --- Handshake (state 1 = status) + Status request ---
            var hostBytes = Encoding.UTF8.GetBytes(host);
            using var outBuf = new MemoryStream();
            using (var hs = new MemoryStream())
            {
                WriteVarInt(hs, -1);
                WriteVarInt(hs, hostBytes.Length);
                hs.Write(hostBytes, 0, hostBytes.Length);
                hs.WriteByte((byte)(port >> 8));
                hs.WriteByte((byte)(port & 0xFF));
                WriteVarInt(hs, 1);
                var payload = hs.ToArray();
                WriteVarInt(outBuf, payload.Length + 1);
                WriteVarInt(outBuf, 0); // packet id 0x00
                outBuf.Write(payload, 0, payload.Length);
            }

            // Status request (packet id 0x00, empty payload)
            outBuf.WriteByte(1);
            outBuf.WriteByte(0);
            var packetBytes = outBuf.ToArray();
            await stream.WriteAsync(packetBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            int len = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
            if (len <= 0 || len > MaxPayload) return null;
            if (await ReadVarIntAsync(stream, ct).ConfigureAwait(false) != 0) return null; // status response id
            int jsonLen = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
            if (jsonLen < 0 || jsonLen > MaxPayload) return null;
            var jsonBytes = new byte[jsonLen];
            await stream.ReadExactlyAsync(jsonBytes, ct).ConfigureAwait(false);

            var result = ParseJson(Encoding.UTF8.GetString(jsonBytes, 0, jsonLen));
            if (result != null)
                result.LatencyMs = sw.ElapsedMilliseconds;
            return result;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to ping server '{hostPort}'", ex);
            return null;
        }
    }

    private static ServerStatusResult? ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var result = new ServerStatusResult();
            if (root.TryGetProperty("description", out var desc))
                result.Motd = FlattenChat(desc);
            if (root.TryGetProperty("version", out var ver) && ver.TryGetProperty("name", out var vn))
                result.Version = vn.GetString() ?? "";
            if (root.TryGetProperty("players", out var players))
            {
                if (players.TryGetProperty("online", out var on)) result.Online = on.GetInt32();
                if (players.TryGetProperty("max", out var mx)) result.Max = mx.GetInt32();
            }
            if (root.TryGetProperty("favicon", out var fav) && fav.ValueKind == JsonValueKind.String)
            {
                var icon = fav.GetString() ?? "";
                var idx = icon.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
                var data = idx >= 0 ? icon[(idx + 7)..] : icon;
                try { result.IconBytes = Convert.FromBase64String(data); }
                catch { }
            }
            return result;
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to parse server status JSON", ex);
            return null;
        }
    }

    /// <summary>Flattens any chat (string, object {text}, or array of texts) into plain §-stripped text.</summary>
    private static string FlattenChat(JsonElement element)
    {
        var sb = new StringBuilder();
        AppendChat(sb, element);
        return ServerText.StripColorCodes(sb.ToString()).Trim();
    }

    private static void AppendChat(StringBuilder sb, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                sb.Append(element.GetString());
                break;
            case JsonValueKind.Object:
                if (element.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    sb.Append(t.GetString());
                if (element.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array)
                    foreach (var child in extra.EnumerateArray())
                        AppendChat(sb, child);
                if (element.TryGetProperty("translate", out var tr) && tr.ValueKind == JsonValueKind.String
                    && element.TryGetProperty("with", out var with) && with.ValueKind == JsonValueKind.Array)
                    foreach (var child in with.EnumerateArray())
                        AppendChat(sb, child);
                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                    AppendChat(sb, child);
                break;
        }
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        var v = (uint)value;
        do
        {
            var b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            stream.WriteByte(b);
        } while (v != 0);
    }

    private static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken ct)
    {
        var value = 0;
        var shift = 0;
        var oneByte = new byte[1];
        for (var i = 0; i < 5; i++)
        {
            await stream.ReadExactlyAsync(oneByte, ct).ConfigureAwait(false);
            var b = oneByte[0];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
        }
        throw new IOException("VarInt too long");
    }
}