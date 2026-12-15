using System;
using System.IO;
using System.IO.Compression;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Instances;

namespace ZenithLauncher.Tests;

public class ServerListRecoveryTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public void DamagedListHeaderCannotTurnExistingServersIntoEmptyList(int offset)
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");
        ServersDatService.Write(path, [new ServerEntry { Name = "Мой сервер", Ip = "localhost" }]);
        var bytes = File.ReadAllBytes(path);
        bytes[offset] = 0;
        File.WriteAllBytes(path, bytes);
        Assert.False(InstanceServerList.TryAdd(scope.Dir, "New", "localhost:25566"));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void DecompressAll_RejectsOversizedGzipPayload()
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            var chunk = new byte[64 * 1024];
            for (int i = 0; i < 4; i++)
                gz.Write(chunk, 0, chunk.Length);
        }
        var gzipBytes = ms.ToArray();

        Assert.Throws<InvalidDataException>(() => ServersDatService.DecompressAll(gzipBytes, maxBytes: 128 * 1024));
    }

    [Fact]
    public void Read_RejectsOverflowingLongArrayLengthInUnknownTag()
    {
        using var scope = new TempAppDataScope();
        var path = Path.Combine(scope.Dir, "servers.dat");

        // Root TAG_Compound (10) "" -> unknown TAG_Long_Array (12) "x" with length 0x20000001 (0x20000001 * 8 overflows int32 to 8)
        byte[] crafted =
        [
            10, 0, 0,
            12, 0, 1, (byte)'x',
            0x20, 0x00, 0x00, 0x01,
            0, 0, 0, 0, 0, 0, 0, 0,
            0
        ];
        File.WriteAllBytes(path, crafted);

        Assert.ThrowsAny<IOException>(() => ServersDatService.Read(path));
    }

    [Fact]
    public void Write_HandlesBareFileNameWithoutDirectoryPart()
    {
        var originalCwd = Directory.GetCurrentDirectory();
        using var scope = new TempAppDataScope();
        try
        {
            Directory.SetCurrentDirectory(scope.Dir);
            ServersDatService.Write("servers.dat", [new ServerEntry { Name = "Local", Ip = "127.0.0.1" }]);
            var readBack = ServersDatService.Read(Path.Combine(scope.Dir, "servers.dat"));
            Assert.Single(readBack);
            Assert.Equal("Local", readBack[0].Name);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
        }
    }
}
