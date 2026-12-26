using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ZenithLauncher.Services;

public class ServerEntry
{
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public byte[] IconBytes { get; set; } = Array.Empty<byte>();
    public bool? AcceptTextures { get; set; }
    public bool HideAddress { get; set; }
    public string Motd { get; set; } = "";
    /// <summary>
    /// Raw NBT of tags the editor does not manage (future flags, game-written
    /// data...), carried through verbatim so saving never strips them.
    /// </summary>
    public List<byte[]> UnknownTags { get; } = new();
}

public static class ServerText
{
    /// <summary>Strips Minecraft § color/format codes (e.g. "§aHello" → "Hello").</summary>
    public static string StripColorCodes(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '§' && i + 1 < s.Length) { i++; continue; }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }
}

public static class ServersDatService
{
    private const byte TagEnd = 0;
    private const byte TagByte = 1;
    private const byte TagShort = 2;
    private const byte TagInt = 3;
    private const byte TagLong = 4;
    private const byte TagFloat = 5;
    private const byte TagDouble = 6;
    private const byte TagByteArray = 7;
    private const byte TagString = 8;
    private const byte TagList = 9;
    private const byte TagCompound = 10;
    private const byte TagIntArray = 11;
    private const byte TagLongArray = 12;

    public const int MaxNbtStringBytes = ushort.MaxValue;
    public const string IconDataUriPrefix = "data:image/png;base64,";
    public const int MaxIconRawBytes = ((MaxNbtStringBytes - 22) / 4) * 3;

    public static bool IsIconWithinNbtLimit(byte[]? iconBytes)
    {
        if (iconBytes == null || iconBytes.Length == 0) return true;
        long base64Length = ((long)iconBytes.Length + 2) / 3 * 4;
        return IconDataUriPrefix.Length + base64Length <= MaxNbtStringBytes;
    }

    public static bool FileExists(string serversDatPath) => File.Exists(serversDatPath);

    private const long MaxRawNbtFileBytes = 64L * 1024 * 1024;

    /// <summary>Reads a (optionally gzipped) root NBT compound, e.g. level.dat or servers.dat.</summary>
    public static Dictionary<string, object?>? ReadNbtFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxRawNbtFileBytes)
                throw new InvalidDataException($"NBT file exceeds maximum allowed size of {MaxRawNbtFileBytes} bytes.");

            var rawBytes = File.ReadAllBytes(path);
            var data = IsGzipMagic(rawBytes) ? DecompressAll(rawBytes) : rawBytes;
            if (data.Length > MaxDecompressedBytes)
                throw new InvalidDataException($"NBT payload exceeds maximum allowed size of {MaxDecompressedBytes} bytes.");

            using var ms = new MemoryStream(data, writable: false);
            return new NbtReader(ms).ReadCompound();
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to read NBT file '{path}'", ex);
            return null;
        }
    }

    public static List<ServerEntry> Read(string path)
    {
        // Only a missing file means an empty list. Callers must not save over a failed read.
        byte[] fileBytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new();
            if (info.Length > MaxRawNbtFileBytes)
                throw new InvalidDataException($"servers.dat exceeds maximum allowed size of {MaxRawNbtFileBytes} bytes.");
            fileBytes = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }

        var payload = IsGzipMagic(fileBytes) ? DecompressAll(fileBytes) : fileBytes;
        if (payload.Length > MaxDecompressedBytes)
            throw new InvalidDataException($"servers.dat payload exceeds maximum allowed size of {MaxDecompressedBytes} bytes.");
        return ParseServers(payload);
    }

    public static void Write(string path, List<ServerEntry> servers)
    {
        bool useGzip = false;
        string rootName = "";
        var unknownRootTags = new List<byte[]>();
        bool replacing = File.Exists(path);
        if (replacing)
        {
            var existingInfo = new FileInfo(path);
            if (existingInfo.Length <= MaxRawNbtFileBytes)
            {
                var existingRaw = File.ReadAllBytes(path);
                useGzip = IsGzipMagic(existingRaw);
                try
                {
                    var existingPayload = useGzip ? DecompressAll(existingRaw) : existingRaw;
                    TryReadRootEnvelope(existingPayload, out rootName, out unknownRootTags);
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
                {
                    LauncherLog.Warn($"Could not preserve unknown root tags while replacing '{path}': {ex.Message}");
                }
            }
            else
            {
                using var fs = File.OpenRead(path);
                useGzip = fs.ReadByte() == 0x1F && fs.ReadByte() == 0x8B;
            }
        }

        if (servers.Count > 10000) throw new InvalidDataException();
        var out_ = new List<byte>();
        out_.Add(TagCompound);
        WriteRawString(out_, rootName);
        out_.Add(TagList);
        WriteRawString(out_, "servers");
        out_.Add(TagCompound);
        WriteRawInt32(out_, servers.Count);
        foreach (var s in servers)
        {
            WriteRawTagString(out_, "name", string.IsNullOrWhiteSpace(s.Name) ? "Server" : s.Name);
            WriteRawTagString(out_, "ip", s.Ip ?? "");
            if (s.AcceptTextures.HasValue)
                WriteRawTagByte(out_, "acceptTextures", (byte)(s.AcceptTextures.Value ? 1 : 0));
            WriteRawTagByte(out_, "hideAddress", (byte)(s.HideAddress ? 1 : 0));
            WriteRawTagByte(out_, "hidden", (byte)(s.HideAddress ? 1 : 0));
            if (s.IconBytes is { Length: > 0 })
            {
                if (!IsIconWithinNbtLimit(s.IconBytes))
                    throw new InvalidDataException($"Server icon exceeds NBT string limit of {MaxNbtStringBytes} bytes.");
                WriteRawTagString(out_, "icon", IconDataUriPrefix + Convert.ToBase64String(s.IconBytes));
            }
            if (!string.IsNullOrWhiteSpace(s.Motd))
                WriteRawTagString(out_, "motd", s.Motd);
            foreach (var raw in s.UnknownTags)
                out_.AddRange(raw);
            out_.Add(TagEnd);
        }
        foreach (var rawRoot in unknownRootTags)
            out_.AddRange(rawRoot);
        out_.Add(TagEnd);

        var bytes = out_.ToArray();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = File.Create(temp))
            {
                if (useGzip)
                {
                    using var gz = new GZipStream(fs, CompressionLevel.Optimal);
                    gz.Write(bytes);
                }
                else fs.Write(bytes);
            }
            if (replacing) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) { LauncherLog.Warn($"Server list temp cleanup failed: {ex.Message}"); }
        }
    }

    private static bool IsGzipMagic(byte[] b) => b.Length >= 2 && b[0] == 0x1F && b[1] == 0x8B;

    internal const int MaxDecompressedBytes = 16 * 1024 * 1024;
    private const int MaxNbtDepth = 64;

    internal static byte[] DecompressAll(byte[] gzip, int maxBytes = MaxDecompressedBytes)
    {
        using var ms = new MemoryStream(gzip);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"Decompressed servers.dat exceeds maximum allowed size of {maxBytes} bytes.");
            outMs.Write(buffer, 0, read);
        }
        return outMs.ToArray();
    }

    /// <summary>
    /// Encodes a string using Java Modified UTF-8 (CESU-8): U+0000 encodes as C0 80 and
    /// supplementary code points (U+10000..U+10FFFF) encode as a 6-byte UTF-16 surrogate pair.
    /// </summary>
    internal static byte[] EncodeModifiedUtf8(string s)
    {
        if (s is null) throw new ArgumentNullException(nameof(s));

        long byteLen = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c >= 0x0001 && c <= 0x007F)
                byteLen += 1;
            else if (c <= 0x07FF)
                byteLen += 2;
            else
                byteLen += 3;

            if (byteLen > MaxNbtStringBytes)
                throw new InvalidDataException($"NBT string exceeds maximum length of {MaxNbtStringBytes} Modified UTF-8 bytes.");
        }

        var output = new byte[(int)byteLen];
        int o = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c >= 0x0001 && c <= 0x007F)
            {
                output[o++] = (byte)c;
            }
            else if (c <= 0x07FF)
            {
                output[o++] = (byte)(0xC0 | ((c >> 6) & 0x1F));
                output[o++] = (byte)(0x80 | (c & 0x3F));
            }
            else
            {
                output[o++] = (byte)(0xE0 | ((c >> 12) & 0x0F));
                output[o++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                output[o++] = (byte)(0x80 | (c & 0x3F));
            }
        }
        return output;
    }

    /// <summary>
    /// Decodes Java Modified UTF-8 (CESU-8), including C0 80 for U+0000 and 6-byte surrogate pairs.
    /// Also accepts standard 4-byte UTF-8 sequences for backward compatibility with older files.
    /// </summary>
    internal static string DecodeModifiedUtf8(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return string.Empty;
        var chars = new char[bytes.Length];
        int c = 0;
        int i = 0;
        while (i < bytes.Length)
        {
            byte b1 = bytes[i++];
            if (b1 < 0x80)
            {
                chars[c++] = (char)b1;
            }
            else if ((b1 & 0xE0) == 0xC0)
            {
                if (i >= bytes.Length)
                    throw new InvalidDataException("Truncated 2-byte Modified UTF-8 sequence.");
                byte b2 = bytes[i++];
                if ((b2 & 0xC0) != 0x80)
                    throw new InvalidDataException("Invalid 2-byte Modified UTF-8 continuation byte.");
                chars[c++] = (char)(((b1 & 0x1F) << 6) | (b2 & 0x3F));
            }
            else if ((b1 & 0xF0) == 0xE0)
            {
                if (i + 1 >= bytes.Length)
                    throw new InvalidDataException("Truncated 3-byte Modified UTF-8 sequence.");
                byte b2 = bytes[i++];
                byte b3 = bytes[i++];
                if ((b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80)
                    throw new InvalidDataException("Invalid 3-byte Modified UTF-8 continuation byte.");
                chars[c++] = (char)(((b1 & 0x0F) << 12) | ((b2 & 0x3F) << 6) | (b3 & 0x3F));
            }
            else if ((b1 & 0xF8) == 0xF0 && b1 <= 0xF4)
            {
                if (i + 2 >= bytes.Length)
                    throw new InvalidDataException("Truncated 4-byte UTF-8 sequence.");
                byte b2 = bytes[i++];
                byte b3 = bytes[i++];
                byte b4 = bytes[i++];
                if ((b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80 || (b4 & 0xC0) != 0x80)
                    throw new InvalidDataException("Invalid 4-byte UTF-8 continuation byte.");
                int codePoint = ((b1 & 0x07) << 18) | ((b2 & 0x3F) << 12) | ((b3 & 0x3F) << 6) | (b4 & 0x3F);
                if (codePoint is < 0x10000 or > 0x10FFFF)
                    throw new InvalidDataException("Out-of-range 4-byte UTF-8 code point.");
                int adjusted = codePoint - 0x10000;
                chars[c++] = (char)(0xD800 + (adjusted >> 10));
                chars[c++] = (char)(0xDC00 + (adjusted & 0x3FF));
            }
            else
            {
                throw new InvalidDataException($"Invalid Modified UTF-8 lead byte 0x{b1:X2}.");
            }
        }
        return new string(chars, 0, c);
    }

    private static void WriteRawString(List<byte> o, string s)
    {
        var b = EncodeModifiedUtf8(s);
        o.Add((byte)(b.Length >> 8)); o.Add((byte)b.Length);
        o.AddRange(b);
    }

    private static void WriteRawInt32(List<byte> o, int v)
    {
        o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v);
    }

    private static void WriteRawTagString(List<byte> o, string name, string value)
    {
        o.Add(TagString); WriteRawString(o, name); WriteRawString(o, value);
    }

    private static void WriteRawTagByte(List<byte> o, string name, byte value)
    {
        o.Add(TagByte); WriteRawString(o, name); o.Add(value);
    }

    /// <summary>Tags managed by the editor; everything else round-trips verbatim.</summary>
    private static readonly HashSet<string> ManagedTags = new(StringComparer.Ordinal)
    {
        "name", "ip", "icon", "acceptTextures", "hidden", "hideAddress", "motd"
    };

    /// <summary>
    /// Index-based NBT parser over the (already decompressed) file bytes.
    /// Unknown tags are sliced out as raw bytes for verbatim passthrough.
    /// </summary>
    private static List<ServerEntry> ParseServers(byte[] data)
    {
        var servers = new List<ServerEntry>();
        int pos = 0;
        int U8() => pos < data.Length ? data[pos++] : throw new EndOfStreamException();
        int U16() { var a = U8(); var b = U8(); return (a << 8) | b; }
        int I32() { var a = U8(); var b = U8(); var c = U8(); var d = U8(); return (a << 24) | (b << 16) | (c << 8) | d; }
        string Str() { var n = U16(); if (pos + n > data.Length) throw new EndOfStreamException(); var s = DecodeModifiedUtf8(data.AsSpan(pos, n)); pos += n; return s; }
        void SkipBytes(long count)
        {
            if (count < 0 || count > data.Length - pos)
                throw new EndOfStreamException();
            pos += (int)count;
        }
        void SkipPayload(int id, int depth = 0)
        {
            if (depth > MaxNbtDepth)
                throw new InvalidDataException("NBT nesting depth limit exceeded.");
            switch (id)
            {
                case 1: SkipBytes(1); break;
                case 2: SkipBytes(2); break;
                case 3: case 5: SkipBytes(4); break;
                case 4: case 6: SkipBytes(8); break;
                case 7:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT byte array length.");
                    SkipBytes(n);
                    break;
                }
                case 8: SkipBytes(U16()); break;
                case 9:
                {
                    var et = U8(); var cnt = I32();
                    if (cnt < 0) throw new InvalidDataException("Negative NBT list length.");
                    if (et == 0 && cnt > 0) throw new InvalidDataException("Invalid NBT list element type.");
                    for (var k = 0; k < cnt; k++) SkipPayload(et, depth + 1);
                    break;
                }
                case 10:
                    while (true) { var t = U8(); if (t == 0) break; Str(); SkipPayload(t, depth + 1); }
                    break;
                case 11:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT int array length.");
                    SkipBytes((long)n * 4L);
                    break;
                }
                case 12:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT long array length.");
                    SkipBytes((long)n * 8L);
                    break;
                }
                default: throw new InvalidDataException($"Unknown NBT tag {id}");
            }
        }

        if (U8() != TagCompound) throw new InvalidDataException();
        Str(); // root name
        bool foundServers = false;
        while (true)
        {
            var tag = U8();
            if (tag == TagEnd) break;
            var name = Str();
            if (name == "servers")
            {
                if (foundServers || tag != TagList) throw new InvalidDataException();
                foundServers = true;
                var elemType = U8();
                var count = I32();
                if (count is < 0 or > 10000 || (count > 0 && elemType != TagCompound))
                    throw new InvalidDataException();
                for (var i = 0; i < count; i++)
                {
                    var entry = new ServerEntry();
                    while (true)
                    {
                        var start = pos;
                        var t = U8();
                        if (t == TagEnd) break;
                        var key = Str();
                        if (t == TagString)
                        {
                            var val = Str();
                            if (!ManagedTags.Contains(key))
                            {
                                entry.UnknownTags.Add(SubArray(data, start, pos));
                            }
                            else switch (key)
                            {
                                case "name": entry.Name = val; break;
                                case "ip": entry.Ip = val; break;
                                case "motd": entry.Motd = val; break;
                                case "icon": entry.IconBytes = DecodeIcon(val); break;
                            }
                        }
                        else if (t == TagByte)
                        {
                            var val = (byte)U8();
                            if (!ManagedTags.Contains(key))
                            {
                                entry.UnknownTags.Add(SubArray(data, start, pos));
                            }
                            else if (key == "acceptTextures") entry.AcceptTextures = val != 0;
                            else if (key == "hidden" || key == "hideAddress") entry.HideAddress = entry.HideAddress || val != 0;
                        }
                        else
                        {
                            SkipPayload(t);
                            if (!ManagedTags.Contains(key))
                                entry.UnknownTags.Add(SubArray(data, start, pos));
                        }
                    }
                    servers.Add(entry);
                }
            }
            else
            {
                SkipPayload(tag);
            }
        }
        // Only an explicit empty list represents zero servers in an existing file.
        if (!foundServers || pos != data.Length) throw new InvalidDataException();
        return servers;
    }

    private static void TryReadRootEnvelope(byte[] data, out string rootName, out List<byte[]> unknownRootTags)
    {
        rootName = "";
        unknownRootTags = new List<byte[]>();
        int pos = 0;
        int U8() => pos < data.Length ? data[pos++] : throw new EndOfStreamException();
        int U16() { var a = U8(); var b = U8(); return (a << 8) | b; }
        int I32() { var a = U8(); var b = U8(); var c = U8(); var d = U8(); return (a << 24) | (b << 16) | (c << 8) | d; }
        string Str() { var n = U16(); if (pos + n > data.Length) throw new EndOfStreamException(); var s = DecodeModifiedUtf8(data.AsSpan(pos, n)); pos += n; return s; }
        void SkipBytes(long count)
        {
            if (count < 0 || count > data.Length - pos) throw new EndOfStreamException();
            pos += (int)count;
        }
        void SkipPayload(int id, int depth = 0)
        {
            if (depth > MaxNbtDepth) throw new InvalidDataException("NBT nesting depth limit exceeded.");
            switch (id)
            {
                case 1: SkipBytes(1); break;
                case 2: SkipBytes(2); break;
                case 3: case 5: SkipBytes(4); break;
                case 4: case 6: SkipBytes(8); break;
                case 7:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT byte array length.");
                    SkipBytes(n);
                    break;
                }
                case 8: SkipBytes(U16()); break;
                case 9:
                {
                    var et = U8(); var cnt = I32();
                    if (cnt < 0) throw new InvalidDataException("Negative NBT list length.");
                    if (et == 0 && cnt > 0) throw new InvalidDataException("Invalid NBT list element type.");
                    for (var k = 0; k < cnt; k++) SkipPayload(et, depth + 1);
                    break;
                }
                case 10:
                    while (true) { var t = U8(); if (t == 0) break; Str(); SkipPayload(t, depth + 1); }
                    break;
                case 11:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT int array length.");
                    SkipBytes((long)n * 4L);
                    break;
                }
                case 12:
                {
                    var n = I32();
                    if (n < 0) throw new InvalidDataException("Negative NBT long array length.");
                    SkipBytes((long)n * 8L);
                    break;
                }
                default: throw new InvalidDataException($"Unknown NBT tag {id}");
            }
        }

        if (U8() != TagCompound) throw new InvalidDataException();
        rootName = Str();
        while (true)
        {
            var start = pos;
            var tag = U8();
            if (tag == TagEnd) break;
            var name = Str();
            SkipPayload(tag);
            if (!string.Equals(name, "servers", StringComparison.Ordinal))
                unknownRootTags.Add(SubArray(data, start, pos));
        }
    }

    private static byte[] SubArray(byte[] data, int start, int end)
    {
        var n = Math.Max(0, end - start);
        var out_ = new byte[n];
        Buffer.BlockCopy(data, start, out_, 0, n);
        return out_;
    }

    private static byte[] DecodeIcon(string val)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(val) || val.Length < 22) return Array.Empty<byte>();
            var idx = val.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
            var data = idx >= 0 ? val[(idx + 7)..] : val;
            var decoded = Convert.FromBase64String(data);
            return decoded.Length > 0 ? decoded : Array.Empty<byte>();
        }
        catch { return Array.Empty<byte>(); }
    }

    private sealed class NbtReader
    {
        private readonly MemoryStream _s;
        private readonly byte[] _buf = new byte[8];

        public NbtReader(MemoryStream s) => _s = s;

        private long Remaining => Math.Max(0, _s.Length - _s.Position);

        private int ReadRequiredByte()
        {
            var b = _s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            return b;
        }

        private static long MinPayloadBytes(int tagType) => tagType switch
        {
            TagByte => 1,
            TagShort => 2,
            TagInt or TagFloat => 4,
            TagLong or TagDouble => 8,
            TagByteArray or TagIntArray or TagLongArray => 4,
            TagString => 2,
            TagList => 5,
            TagCompound => 1,
            _ => throw new InvalidDataException($"Unknown NBT tag {tagType}.")
        };

        public Dictionary<string, object?>? ReadCompound()
        {
            var type = ReadRequiredByte();
            if (type == TagEnd) return null;
            if (type != TagCompound) return null;
            _ = ReadString();
            return (Dictionary<string, object?>)ReadPayload(TagCompound, 0)!;
        }

        private object? ReadPayload(int type, int depth)
        {
            if (depth > MaxNbtDepth)
                throw new InvalidDataException("NBT nesting depth limit exceeded.");

            switch (type)
            {
                case TagByte: return (byte)ReadRequiredByte();
                case TagShort: return (short)ReadUInt16();
                case TagInt: return ReadInt32();
                case TagLong: return ReadInt64();
                case TagFloat: return ReadSingle();
                case TagDouble: return ReadDouble();
                case TagByteArray:
                {
                    var len = ReadInt32();
                    if (len < 0 || len > Remaining)
                        throw new InvalidDataException("Invalid NBT byte array length.");
                    var arr = new byte[len];
                    ReadN(arr, len);
                    return arr;
                }
                case TagString: return ReadString();
                case TagList:
                {
                    var elemType = ReadRequiredByte();
                    var count = ReadInt32();
                    if (count < 0 || count > 1_000_000)
                        throw new InvalidDataException("Invalid NBT list length.");
                    if (elemType == TagEnd)
                    {
                        if (count > 0)
                            throw new InvalidDataException("Invalid NBT list element type.");
                        return new List<(string, object?)>();
                    }
                    var minElemBytes = MinPayloadBytes(elemType);
                    if ((long)count * minElemBytes > Remaining)
                        throw new InvalidDataException("NBT list length exceeds remaining payload.");
                    var list = new List<(string, object?)>(Math.Min(count, 1024));
                    for (var i = 0; i < count; i++)
                        list.Add(("", ReadPayload(elemType, depth + 1)));
                    return list;
                }
                case TagCompound:
                {
                    var d = new Dictionary<string, object?>();
                    while (true)
                    {
                        var t = ReadRequiredByte();
                        if (t == TagEnd) break;
                        var name = ReadString();
                        d[name] = ReadPayload(t, depth + 1);
                    }
                    return d;
                }
                case TagIntArray:
                {
                    var len = ReadInt32();
                    if (len < 0 || (long)len * 4L > Remaining)
                        throw new InvalidDataException("Invalid NBT int array length.");
                    var arr = new int[len];
                    for (var i = 0; i < len; i++) arr[i] = ReadInt32();
                    return arr;
                }
                case TagLongArray:
                {
                    var len = ReadInt32();
                    if (len < 0 || (long)len * 8L > Remaining)
                        throw new InvalidDataException("Invalid NBT long array length.");
                    var arr = new long[len];
                    for (var i = 0; i < len; i++) arr[i] = ReadInt64();
                    return arr;
                }
                default:
                    throw new InvalidDataException($"Unknown NBT tag {type}.");
            }
        }

        private string ReadString()
        {
            var len = ReadUInt16();
            if (len > Remaining)
                throw new EndOfStreamException();
            var bytes = new byte[len];
            ReadN(bytes, len);
            return DecodeModifiedUtf8(bytes);
        }

        private void ReadN(byte[] buffer, int len)
        {
            var read = 0;
            while (read < len)
            {
                var r = _s.Read(buffer, read, len - read);
                if (r <= 0) throw new EndOfStreamException();
                read += r;
            }
        }

        private int ReadUInt16() { ReadN(_buf, 2); return (_buf[0] << 8) | _buf[1]; }
        private int ReadInt32() { ReadN(_buf, 4); return (_buf[0] << 24) | (_buf[1] << 16) | (_buf[2] << 8) | _buf[3]; }
        private long ReadInt64() { ReadN(_buf, 8); long v = 0; for (var i = 0; i < 8; i++) v = (v << 8) | _buf[i]; return v; }
        private float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());
        private double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());
    }
}
