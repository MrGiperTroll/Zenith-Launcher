using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Xunit;
using ZenithLauncher.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Tests;

public class SkinAndAuthlibRegressionTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != null)
                RequestedUris.Add(request.RequestUri);
            return Task.FromResult(responder(request));
        }
    }

    private static byte[] BuildSolidSkinPng(byte r, byte g, byte b)
    {
        const int w = 64, h = 64;
        var pixels = new int[w * h];
        var color = unchecked((int)((0xFFu << 24) | ((uint)r << 16) | ((uint)g << 8) | b));
        Array.Fill(pixels, color);
        using var wb = new WriteableBitmap(
            new PixelSize(w, h),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
        {
            for (int y = 0; y < h; y++)
                System.Runtime.InteropServices.Marshal.Copy(pixels, y * w, IntPtr.Add(fb.Address, y * fb.RowBytes), w);
        }
        using var ms = new MemoryStream();
        wb.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    private static byte[] CreateMinimalSkinHeader()
    {
        var valid = new byte[32];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Array.Copy(sig, valid, sig.Length);
        valid[11] = 13;
        valid[12] = (byte)'I';
        valid[13] = (byte)'H';
        valid[14] = (byte)'D';
        valid[15] = (byte)'R';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(16, 4), 64);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(valid.AsSpan(20, 4), 64);
        return valid;
    }

    [Fact]
    public void TryNormalizeSkinTextureUrl_UpgradesOnlyElyByAndMojangHosts()
    {
        Assert.True(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://ely.by/storage/skins/abc.png", out var elyUri));
        Assert.Equal("https://ely.by/storage/skins/abc.png", elyUri!.AbsoluteUri);

        Assert.True(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://skinsystem.ely.by/skins/test.png", out var elySubUri));
        Assert.Equal("https://skinsystem.ely.by/skins/test.png", elySubUri!.AbsoluteUri);

        Assert.True(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://textures.minecraft.net/texture/xyz", out var mojangUri));
        Assert.Equal("https://textures.minecraft.net/texture/xyz", mojangUri!.AbsoluteUri);

        Assert.False(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://evil-ely.by/storage/skins/abc.png", out _));
        Assert.False(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://user:pass@ely.by/storage/skins/abc.png", out _));
        Assert.False(MinecraftSkinLibrary.TryNormalizeSkinTextureUrl("http://example.com/skin.png", out _));
    }

    [Fact]
    public async Task FetchByUsername_ElyBy_UpgradesHttpTextureUrlAndPreservesSlimVariant()
    {
        var png = CreateMinimalSkinHeader();
        using var handler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://skinsystem.ely.by/textures/ElyUser")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"SKIN":{"url":"http://ely.by/storage/skins/abc.png","metadata":{"model":"slim"}}}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
            if (uri == "https://ely.by/storage/skins/abc.png")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(png)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);

        var (bytes, variant) = await MinecraftSkinLibrary.FetchByUsernameCoreAsync(
            "ElyUser", preferElyBy: true, http, TestContext.Current.CancellationToken);

        Assert.Equal(png, bytes);
        Assert.Equal("slim", variant);
        Assert.DoesNotContain(handler.RequestedUris, u => u.Host.Contains("mojang", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(handler.RequestedUris, u => u.Host.Contains("mc-heads", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FetchByUsername_ElyBy_Handles204AndUpgrades301HttpRedirect()
    {
        var png = CreateMinimalSkinHeader();
        using var handler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://skinsystem.ely.by/textures/RedirUser")
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            if (uri == "https://skinsystem.ely.by/skins/RedirUser.png")
            {
                var redir = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redir.Headers.Location = new Uri("http://ely.by/storage/skins/redir.png");
                return redir;
            }
            if (uri == "https://ely.by/storage/skins/redir.png")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(png)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);

        var (bytes, variant) = await MinecraftSkinLibrary.FetchByUsernameCoreAsync(
            "RedirUser", preferElyBy: true, http, TestContext.Current.CancellationToken);

        Assert.Equal(png, bytes);
        Assert.Equal("classic", variant);
        Assert.Contains(handler.RequestedUris, u => u.AbsoluteUri == "https://ely.by/storage/skins/redir.png");
    }

    [Fact]
    public async Task ReadBoundedBytes_StillBlocksHttpRedirectToUntrustedHost()
    {
        using var handler = new StubHttpHandler(req =>
        {
            var redir = new HttpResponseMessage(HttpStatusCode.Found);
            redir.Headers.Location = new Uri("http://evil.example/skin.png");
            return redir;
        });
        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MinecraftSkinLibrary.ReadBoundedBytesAsync(
                http,
                new Uri("https://skinsystem.ely.by/skins/BadRedir.png"),
                64 * 1024,
                TestContext.Current.CancellationToken,
                MinecraftSkinLibrary.NormalizeSkinRedirectUri));
    }

    [Fact]
    public async Task FetchByUsername_Offline_FallsBackToMinotarAndRejectsHtml()
    {
        var png = CreateMinimalSkinHeader();
        using var fallbackHandler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://api.mojang.com/users/profiles/minecraft/OfflineGuy")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (uri == "https://mc-heads.net/skin/OfflineGuy")
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (uri == "https://minotar.net/skin/OfflineGuy")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var fallbackHttp = new HttpClient(fallbackHandler);

        var (bytes, variant) = await MinecraftSkinLibrary.FetchByUsernameCoreAsync(
            "OfflineGuy", preferElyBy: false, fallbackHttp, TestContext.Current.CancellationToken);
        Assert.Equal(png, bytes);
        Assert.Equal("classic", variant);

        using var htmlHandler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://mc-heads.net/skin/HtmlGuy")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>error</html>") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var htmlHttp = new HttpClient(htmlHandler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MinecraftSkinLibrary.FetchByUsernameCoreAsync(
                "HtmlGuy", preferElyBy: false, htmlHttp, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task AccountRow_ScopesCacheByType_RendersElyByHead_AndDeletesCorruptCache()
    {
        using var scope = new TempAppDataScope();
        AccountRow.ClearMemoryCache();

        var msPath = AccountRow.DiskPath(AccountType.Microsoft, "SameName");
        var elyPath = AccountRow.DiskPath(AccountType.ElyBy, "SameName");
        var offPath = AccountRow.DiskPath(AccountType.Offline, "SameName");
        Assert.NotEqual(msPath, elyPath);
        Assert.NotEqual(msPath, offPath);
        Assert.NotEqual(elyPath, offPath);

        Directory.CreateDirectory(Path.GetDirectoryName(msPath)!);
        var validSkin = BuildSolidSkinPng(220, 40, 60);
        await File.WriteAllBytesAsync(msPath, validSkin, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(elyPath, validSkin, TestContext.Current.CancellationToken);

        AccountRow.InvalidateCache(AccountType.Microsoft, "SameName");
        Assert.False(File.Exists(msPath));
        Assert.True(File.Exists(elyPath));

        // Corrupt disk file is purged instead of sticking forever.
        await File.WriteAllTextAsync(offPath, "not-a-png", TestContext.Current.CancellationToken);
        using (var row = new AccountRow(new AccountModel { Username = "SameName", Type = AccountType.Offline }))
        {
            Assert.False(row.HasHead);
        }
        Assert.False(File.Exists(offPath));

        // Ely.by avatar fetches from skinsystem.ely.by (upgrading http://ely.by/... -> https://) and renders PNG head.
        using var elyHandler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://skinsystem.ely.by/textures/SameName")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"SKIN":{"url":"http://ely.by/storage/skins/same.png"}}""", Encoding.UTF8, "application/json")
                };
            }
            if (uri == "https://ely.by/storage/skins/same.png")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validSkin) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var elyHttp = new HttpClient(elyHandler);

        var elyHead = await AccountRow.FetchHeadAvatarBytesAsync(
            AccountType.ElyBy, "SameName", elyHttp, TestContext.Current.CancellationToken);
        Assert.NotNull(elyHead);
        Assert.True(MinecraftSkinLibrary.IsPngBytes(elyHead));
        Assert.DoesNotContain(elyHandler.RequestedUris, u => u.Host.Contains("mc-heads", StringComparison.OrdinalIgnoreCase));

        // Offline avatar skips HTML mc-heads response and falls back to minotar.
        var fallbackPng = BuildSolidSkinPng(30, 180, 90);
        using var offHandler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri == "https://mc-heads.net/avatar/OfflineNick/32")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>bad</html>") };
            if (uri == "https://minotar.net/helm/OfflineNick/32.png")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fallbackPng) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var offHttp = new HttpClient(offHandler);

        var offHead = await AccountRow.FetchHeadAvatarBytesAsync(
            AccountType.Offline, "OfflineNick", offHttp, TestContext.Current.CancellationToken);
        Assert.Equal(fallbackPng, offHead);
    }

    [Fact]
    public void Authlib_ReadsBuildNumber_SchedulesUpdate_AndParsesMetadataBuild()
    {
        using var scope = new TempAppDataScope();

        string WriteJarWithManifest(string name, string? manifestContent)
        {
            var path = Path.Combine(scope.Dir, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            if (manifestContent != null)
            {
                var entry = zip.CreateEntry("META-INF/MANIFEST.MF");
                using var writer = new StreamWriter(entry.Open());
                writer.Write(manifestContent);
            }
            return path;
        }

        var oldJar = WriteJarWithManifest("old.jar", "Manifest-Version: 1.0\r\nBuild-Number: 53\r\n");
        var newJar = WriteJarWithManifest("new.jar", "Manifest-Version: 1.0\r\nBuild-Number: 56\r\n");
        var noManifestJar = WriteJarWithManifest("empty.jar", null);

        Assert.Equal(53, LaunchService.TryReadAuthlibBuildNumber(oldJar));
        Assert.Equal(56, LaunchService.TryReadAuthlibBuildNumber(newJar));
        Assert.Null(LaunchService.TryReadAuthlibBuildNumber(noManifestJar));

        var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(LaunchService.ShouldCheckAuthlibUpdate(53, now, now));
        Assert.True(LaunchService.ShouldCheckAuthlibUpdate(null, now, now));
        Assert.False(LaunchService.ShouldCheckAuthlibUpdate(56, now.AddDays(-1), now));
        Assert.True(LaunchService.ShouldCheckAuthlibUpdate(56, now.AddDays(-8), now));

        var validHash = new string('b', 64);
        Assert.True(LaunchService.TryParseAuthlibMetadata(
            "{\"build_number\":56,\"download_url\":\"https://authlib-injector.yushi.moe/artifact/56/authlib-injector-1.2.8.jar\",\"checksums\":{\"sha256\":\"" + validHash + "\"}}",
            out var dlUrl,
            out var sha,
            out var build));
        Assert.Equal(56, build);
        Assert.Equal(validHash, sha);
        Assert.EndsWith("authlib-injector-1.2.8.jar", dlUrl, StringComparison.Ordinal);
    }
}
