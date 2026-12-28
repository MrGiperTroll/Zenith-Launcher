using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    private const int MaxPayload = 2 * 1024 * 1024;
    private const int MaxLegacyChars = 4096;
    private const ushort DnsTypeSrv = 0x0021;
    private const uint DnsQueryStandard = 0;
    private const int DnsFreeRecordList = 1;
    private static readonly Regex TranslatePlaceholderRegex = new(@"%(?:(\d+)\$)?s", RegexOptions.Compiled);

    internal static (string Host, int Port) ParseHostPort(string hostPort)
    {
        var (host, port, _) = ParseHostPortWithFlag(hostPort);
        return (host, port);
    }

    internal static (string Host, int Port, bool HasExplicitPort) ParseHostPortWithFlag(string hostPort)
    {
        var trimmed = hostPort?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return (string.Empty, DefaultPort, false);

        if (trimmed[0] == '[')
        {
            var closeIdx = trimmed.IndexOf(']');
            if (closeIdx <= 1)
                return (string.Empty, DefaultPort, false);

            var ipv6Host = trimmed[1..closeIdx].Trim();
            var remainder = trimmed[(closeIdx + 1)..];
            if (remainder.Length == 0)
                return (ipv6Host, DefaultPort, false);

            if (remainder[0] == ':' &&
                int.TryParse(remainder[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var v6Port) &&
                v6Port > 0 && v6Port < 65536)
            {
                return (ipv6Host, v6Port, true);
            }

            return (string.Empty, DefaultPort, false);
        }

        if (trimmed.Count(c => c == ':') > 1)
            return (trimmed, DefaultPort, false);

        var idx = trimmed.IndexOf(':');
        if (idx >= 0)
        {
            var hostPart = trimmed[..idx].Trim();
            var portPart = trimmed[(idx + 1)..].Trim();
            if (hostPart.Length == 0 || portPart.Length == 0)
                return (string.Empty, DefaultPort, false);

            if (int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out var p) &&
                p > 0 && p < 65536)
            {
                return (hostPart, p, true);
            }

            return (string.Empty, DefaultPort, false);
        }

        return (trimmed, DefaultPort, false);
    }

    internal static (string TargetHost, int Port)? TryResolveSrvWindows(string host)
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(host) ||
            IPAddress.TryParse(host, out _))
        {
            return null;
        }

        IntPtr recordsPtr = IntPtr.Zero;
        try
        {
            var status = DnsQuery($"_minecraft._tcp.{host}", DnsTypeSrv, DnsQueryStandard, IntPtr.Zero, out recordsPtr, IntPtr.Zero);
            if (status != 0 || recordsPtr == IntPtr.Zero)
                return null;

            string? bestTarget = null;
            int bestPort = DefaultPort;
            ushort bestPriority = ushort.MaxValue;
            int bestWeight = -1;

            for (var ptr = recordsPtr; ptr != IntPtr.Zero;)
            {
                var record = Marshal.PtrToStructure<DnsRecordSrv>(ptr);
                if (record.wType == DnsTypeSrv && record.pNameTarget != IntPtr.Zero)
                {
                    var target = Marshal.PtrToStringUni(record.pNameTarget)?.Trim().TrimEnd('.');
                    if (!string.IsNullOrWhiteSpace(target) && record.wPort > 0)
                    {
                        if (bestTarget == null ||
                            record.wPriority < bestPriority ||
                            (record.wPriority == bestPriority && record.wWeight > bestWeight))
                        {
                            bestTarget = target;
                            bestPort = record.wPort;
                            bestPriority = record.wPriority;
                            bestWeight = record.wWeight;
                        }
                    }
                }
                ptr = record.pNext;
            }

            return bestTarget != null ? (bestTarget, bestPort) : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (recordsPtr != IntPtr.Zero)
                DnsRecordListFree(recordsPtr, DnsFreeRecordList);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecordSrv
    {
        public IntPtr pNext;
        public IntPtr pName;
        public ushort wType;
        public ushort wDataLength;
        public uint flags;
        public uint dwTtl;
        public uint dwReserved;
        public IntPtr pNameTarget;
        public ushort wPriority;
        public ushort wWeight;
        public ushort wPort;
        public ushort wPad;
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DnsQuery(
        string pszName,
        ushort wType,
        uint options,
        IntPtr pExtra,
        out IntPtr ppQueryResults,
        IntPtr pReserved);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsRecordListFree(IntPtr pRecordList, int freeType);

    public static Task<ServerStatusResult?> PingAsync(string hostPort, int timeoutMs = 4000) =>
        PingCoreAsync(hostPort, timeoutMs, publicOnly: false, allowLoopback: true, CancellationToken.None);

    internal static Task<ServerStatusResult?> PingProfileAsync(string hostPort, string? gameVersion, CancellationToken ct) =>
        PingCoreAsync(hostPort, 4000, publicOnly: false, allowLoopback: true, ct,
            protocol: gameVersion is "1.16.4" or "1.16.5" ? 754 : -1);

    internal static Task<ServerStatusResult?> PingPublicAsync(
        string rawAddress,
        int timeoutMs = 4000,
        bool allowLoopback = false,
        CancellationToken ct = default) =>
        PingCoreAsync(rawAddress, timeoutMs, publicOnly: true, allowLoopback, ct);

    private static async Task<ServerStatusResult?> PingCoreAsync(
        string hostPort,
        int timeoutMs,
        bool publicOnly,
        bool allowLoopback,
        CancellationToken outerCt,
        int protocol = -1)
    {
        var (host, port, hasExplicitPort) = ParseHostPortWithFlag(hostPort);
        if (string.IsNullOrWhiteSpace(host)) return null;

        var effectiveTimeoutMs = Math.Clamp(timeoutMs <= 0 ? 4000 : timeoutMs, 100, 30000);
        using var timeoutCts = new CancellationTokenSource(effectiveTimeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt, timeoutCts.Token);
        var ct = linkedCts.Token;

        var connectHost = host;
        var connectPort = port;
        if (!hasExplicitPort && !IPAddress.TryParse(host, out _))
        {
            try
            {
                var srv = await Task.Run(() => TryResolveSrvWindows(host), ct).WaitAsync(ct).ConfigureAwait(false);
                if (srv != null &&
                    (!publicOnly || NetworkUrlSafety.IsHostAllowed(srv.Value.TargetHost, disallowLoopback: !allowLoopback)))
                {
                    connectHost = srv.Value.TargetHost;
                    connectPort = srv.Value.Port;
                }
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested || outerCt.IsCancellationRequested)
            {
                return null;
            }
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ssrfBlocked = false;
        try
        {
            // SRV selects the TCP endpoint. Virtual hosts still need the requested server in the handshake.
            var modern = await TryModernPingAsync(connectHost, connectPort, host, port, protocol,
                publicOnly, allowLoopback, ct).ConfigureAwait(false);
            if (modern != null)
            {
                modern.LatencyMs = sw.ElapsedMilliseconds;
                return modern;
            }
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested || outerCt.IsCancellationRequested)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            ssrfBlocked = true;
            LauncherLog.Warn($"Blocked server ping to '{hostPort}': {ex.Message}");
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Modern ping failed for '{hostPort}', trying legacy 0xFE 0x01: {ex.Message}");
        }

        if (ssrfBlocked || ct.IsCancellationRequested)
            return null;

        try
        {
            var legacy = await TryLegacyPingAsync(connectHost, connectPort, publicOnly, allowLoopback, ct).ConfigureAwait(false);
            if (legacy != null)
                legacy.LatencyMs = sw.ElapsedMilliseconds;
            return legacy;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested || outerCt.IsCancellationRequested)
        {
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            LauncherLog.Warn($"Blocked legacy server ping to '{hostPort}': {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to ping server '{hostPort}'", ex);
            return null;
        }
    }

    private static async Task<ServerStatusResult?> TryModernPingAsync(
        string connectHost,
        int connectPort,
        string host,
        int port,
        int protocol,
        bool publicOnly,
        bool allowLoopback,
        CancellationToken ct)
    {
        using var client = publicOnly
            ? await ConnectValidatedTcpClientAsync(connectHost, connectPort, allowLoopback, ct).ConfigureAwait(false)
            : await ConnectUnrestrictedTcpClientAsync(connectHost, connectPort, ct).ConfigureAwait(false);
        if (client == null || !client.Connected) return null;

        await using var stream = client.GetStream();

        // --- Handshake (state 1 = status) + Status request ---
        var hostBytes = Encoding.UTF8.GetBytes(host);
        using var outBuf = new MemoryStream();
        using (var hs = new MemoryStream())
        {
            WriteVarInt(hs, protocol);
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

        return ParseJson(Encoding.UTF8.GetString(jsonBytes, 0, jsonLen));
    }

    private static async Task<ServerStatusResult?> TryLegacyPingAsync(
        string host,
        int port,
        bool publicOnly,
        bool allowLoopback,
        CancellationToken ct)
    {
        using var client = publicOnly
            ? await ConnectValidatedTcpClientAsync(host, port, allowLoopback, ct).ConfigureAwait(false)
            : await ConnectUnrestrictedTcpClientAsync(host, port, ct).ConfigureAwait(false);
        if (client == null || !client.Connected) return null;

        await using var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 0xFE, 0x01 }, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var header = new byte[3];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        if (header[0] != 0xFF)
            return null;

        int charCount = (header[1] << 8) | header[2];
        if (charCount <= 0 || charCount > MaxLegacyChars)
            return null;

        var utf16Bytes = new byte[charCount * 2];
        await stream.ReadExactlyAsync(utf16Bytes, ct).ConfigureAwait(false);
        var raw = Encoding.BigEndianUnicode.GetString(utf16Bytes);
        return ParseLegacyPingString(raw);
    }

    internal static ServerStatusResult? ParseLegacyPingString(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return null;

        // 1.4 - 1.6 format: §1\0<protocol>\0<version>\0<motd>\0<online>\0<max>
        if (raw.StartsWith("§1\0", StringComparison.Ordinal))
        {
            var fields = raw.Split('\0');
            if (fields.Length < 6)
                return null;

            int.TryParse(fields[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var online);
            int.TryParse(fields[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max);
            return new ServerStatusResult
            {
                Version = fields[2].Trim(),
                Motd = ServerText.StripColorCodes(fields[3]).Trim(),
                Online = Math.Max(0, online),
                Max = Math.Max(0, max)
            };
        }

        // Beta 1.8 - 1.3 format: <motd>§<online>§<max>
        var lastSep = raw.LastIndexOf('§');
        if (lastSep <= 0)
            return null;
        var prevSep = raw.LastIndexOf('§', lastSep - 1);
        if (prevSep <= 0)
            return null;

        var motdPart = raw[..prevSep];
        var onlinePart = raw[(prevSep + 1)..lastSep];
        var maxPart = raw[(lastSep + 1)..];
        if (!int.TryParse(onlinePart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var betaOnline) ||
            !int.TryParse(maxPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var betaMax))
        {
            return null;
        }

        return new ServerStatusResult
        {
            Motd = ServerText.StripColorCodes(motdPart).Trim(),
            Online = Math.Max(0, betaOnline),
            Max = Math.Max(0, betaMax)
        };
    }

    private static async Task<TcpClient> ConnectUnrestrictedTcpClientAsync(string host, int port, CancellationToken ct)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<TcpClient?> ConnectValidatedTcpClientAsync(
        string host,
        int port,
        bool allowLoopback,
        CancellationToken ct)
    {
        IPAddress[] addresses = await NetworkUrlSafety
            .ResolveAndValidateAddressesAsync(host, disallowLoopback: !allowLoopback, ct)
            .ConfigureAwait(false);

        Exception? lastError = null;
        foreach (var addr in addresses)
        {
            var client = new TcpClient(addr.AddressFamily);
            try
            {
                await client.ConnectAsync(addr, port, ct).ConfigureAwait(false);
                return client;
            }
            catch (OperationCanceledException)
            {
                client.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                client.Dispose();
                lastError = ex;
            }
        }

        if (lastError != null)
            throw lastError;
        return null;
    }

    private static ServerStatusResult? ParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var result = new ServerStatusResult();
            if (root.TryGetProperty("description", out var desc))
                result.Motd = FlattenChat(desc);
            if (root.TryGetProperty("version", out var ver) &&
                ver.ValueKind == JsonValueKind.Object &&
                ver.TryGetProperty("name", out var vn) &&
                vn.ValueKind == JsonValueKind.String)
            {
                result.Version = vn.GetString() ?? "";
            }
            if (root.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Object)
            {
                if (players.TryGetProperty("online", out var on) &&
                    on.ValueKind == JsonValueKind.Number &&
                    on.TryGetInt32(out var onlineCount))
                {
                    result.Online = onlineCount;
                }
                if (players.TryGetProperty("max", out var mx) &&
                    mx.ValueKind == JsonValueKind.Number &&
                    mx.TryGetInt32(out var maxCount))
                {
                    result.Max = maxCount;
                }
            }
            if (root.TryGetProperty("favicon", out var fav) && fav.ValueKind == JsonValueKind.String)
            {
                var icon = fav.GetString() ?? "";
                var idx = icon.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
                var data = idx >= 0 ? icon[(idx + 7)..] : icon;
                try { result.IconBytes = Convert.FromBase64String(data); }
                catch (FormatException ex) { LauncherLog.Warn($"Ignored invalid server favicon base64: {ex.Message}"); }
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
                if (element.TryGetProperty("translate", out var tr) && tr.ValueKind == JsonValueKind.String)
                {
                    var template = tr.GetString() ?? string.Empty;
                    if (element.TryGetProperty("with", out var with) && with.ValueKind == JsonValueKind.Array)
                    {
                        var args = new List<string>();
                        foreach (var child in with.EnumerateArray())
                        {
                            var argSb = new StringBuilder();
                            AppendChat(argSb, child);
                            args.Add(argSb.ToString());
                        }
                        sb.Append(FormatTranslateTemplate(template, args));
                    }
                    else
                    {
                        sb.Append(template);
                    }
                }
                if (element.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Array)
                    foreach (var child in extra.EnumerateArray())
                        AppendChat(sb, child);
                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                    AppendChat(sb, child);
                break;
        }
    }

    private static string FormatTranslateTemplate(string template, IReadOnlyList<string> args)
    {
        if (string.IsNullOrEmpty(template) || args.Count == 0)
            return template;

        int nextArg = 0;
        return TranslatePlaceholderRegex.Replace(template, match =>
        {
            if (match.Groups[1].Success)
            {
                if (int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pos) &&
                    pos >= 1 && pos <= args.Count)
                {
                    return args[pos - 1];
                }
                return match.Value;
            }
            return nextArg < args.Count ? args[nextArg++] : match.Value;
        });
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
