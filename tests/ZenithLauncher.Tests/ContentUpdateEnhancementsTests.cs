using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Models.Catalog;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;

namespace ZenithLauncher.Tests;

public sealed class ContentUpdateEnhancementsTests
{
    private sealed class MockHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<string> RequestBodies { get; } = new();
        public List<Uri?> RequestUris { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri);
            if (request.Content != null)
                RequestBodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            return await responder(request, cancellationToken);
        }
    }

    private static string Sha512Hex(byte[] data) =>
        Convert.ToHexStringLower(SHA512.HashData(data));

    private static string Sha1Hex(byte[] data) =>
        Convert.ToHexStringLower(SHA1.HashData(data));

    private static byte[] CreateMinimalZipPayload(string marker)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("pack.mcmeta");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write($$$"""{"pack":{"pack_format":48,"description":"{{{marker}}}"}}""");
        }
        return ms.ToArray();
    }

    private static InstanceModel CreateInstance(string rootDir, string name = "EnhancementsTest")
    {
        var instDir = Path.Combine(rootDir, "instances", name);
        Directory.CreateDirectory(Path.Combine(instDir, "mods"));
        return new InstanceModel
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = "1.21.1",
            LoaderType = "Fabric",
            Path = instDir
        };
    }

    [Fact]
    public async Task CheckAndApply_Murmur2ManualCurseForgeMod_UpdatesAndWritesRegistry()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldBytes = CreateMinimalZipPayload("old-cf-mod");
        var newBytes = CreateMinimalZipPayload("new-cf-mod");
        var newSha1 = Sha1Hex(newBytes);

        var oldPath = Path.Combine(modsDir, "manual-cf-1.0.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes, ct);
        var expectedFp = CurseForgeApiService.ComputeMurmur2Fingerprint(oldPath);

        const string downloadUrl = "https://edge.forgecdn.net/files/999/manual-cf-2.0.jar";
        var handler = new MockHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == ContentUpdateService.ModrinthUpdateEndpoint)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                });
            if (req.RequestUri?.AbsoluteUri == downloadUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(newBytes)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var service = new ContentUpdateService(handler)
        {
            CurseForgeFingerprintMatcher = (fps, _) =>
            {
                Assert.Contains(expectedFp, fps);
                return Task.FromResult(new Dictionary<uint, (long ProjectId, long FileId, string FileName)>
                {
                    [expectedFp] = (123456, 1001, "manual-cf-1.0.jar")
                });
            },
            CurseForgeVersionsProvider = (projectId, _) =>
            {
                Assert.Equal("123456", projectId);
                return Task.FromResult(new List<ModrinthProjectVersion>
                {
                    new()
                    {
                        Id = "1002",
                        VersionNumber = "2.0.0",
                        Name = "Manual CF 2.0.0",
                        DatePublished = DateTime.UtcNow,
                        GameVersions = new[] { "1.21.1" },
                        Loaders = new[] { "fabric" },
                        Files = new List<ModrinthVersionFile>
                        {
                            new()
                            {
                                Filename = "manual-cf-2.0.jar",
                                Url = downloadUrl,
                                IsPrimary = true,
                                Sha1 = newSha1
                            }
                        }
                    }
                });
            }
        };

        var updates = await service.CheckUpdatesAsync(instance, "mod", cancellationToken: ct);
        var candidate = Assert.Single(updates);
        Assert.Equal("CurseForge", candidate.Source);
        Assert.Equal("cf-123456", candidate.ProjectId);
        Assert.Equal("1002", candidate.VersionId);
        Assert.Equal(newSha1, candidate.ExpectedSha1);

        var applied = await service.ApplyUpdateAsync(instance, "mod", candidate, cancellationToken: ct);
        Assert.True(applied.Success, applied.Error);
        Assert.True(File.Exists(Path.Combine(modsDir, "manual-cf-2.0.jar")));
        Assert.False(File.Exists(oldPath));
        Assert.True(File.Exists(applied.BackupFilePath));

        var registry = ContentInstalledRegistry.LoadMap(instance.Path);
        Assert.True(registry.TryGetValue("cf-123456", out var savedName));
        Assert.Equal("manual-cf-2.0.jar", savedName);
    }

    [Fact]
    public async Task CheckUpdates_Murmur2SkipsWhenCurrentFileIdMatchesLatest()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var oldPath = Path.Combine(instance.Path, "mods", "same-file.jar");
        await File.WriteAllBytesAsync(oldPath, CreateMinimalZipPayload("same"), ct);
        var expectedFp = CurseForgeApiService.ComputeMurmur2Fingerprint(oldPath);

        var handler = new MockHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        }));

        var service = new ContentUpdateService(handler)
        {
            CurseForgeFingerprintMatcher = (_, _) => Task.FromResult(
                new Dictionary<uint, (long ProjectId, long FileId, string FileName)>
                {
                    [expectedFp] = (55555, 2001, "same-file.jar")
                }),
            CurseForgeVersionsProvider = (_, _) => Task.FromResult(new List<ModrinthProjectVersion>
            {
                new()
                {
                    Id = "2001",
                    VersionNumber = "1.0.0",
                    DatePublished = DateTime.UtcNow,
                    GameVersions = new[] { "1.21.1" },
                    Loaders = new[] { "fabric" },
                    Files = new List<ModrinthVersionFile>
                    {
                        new()
                        {
                            Filename = "renamed-but-same-id.jar",
                            Url = "https://edge.forgecdn.net/files/2001/renamed-but-same-id.jar",
                            IsPrimary = true
                        }
                    }
                }
            })
        };

        var updates = await service.CheckUpdatesAsync(instance, "mod", cancellationToken: ct);
        Assert.Empty(updates);
    }

    [Theory]
    [InlineData("active", "d1")]
    [InlineData("disabled", "d1")]
    [InlineData("missing", "d1")]
    [InlineData("active", "wrong-pin")]
    public async Task ModUpdate_ParsesModrinthRequiredDependencies_AndInstallsMissingOnApply(string existing, string resolvedPin)
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldBytes = CreateMinimalZipPayload("main-v1");
        var newBytes = CreateMinimalZipPayload("main-v2");
        var depBytes = CreateMinimalZipPayload("dep-lib-v1");
        var oldHash = Sha512Hex(oldBytes);
        var newHash = Sha512Hex(newBytes);
        var depHash = Sha512Hex(depBytes);

        await File.WriteAllBytesAsync(Path.Combine(modsDir, "main-1.0.jar"), oldBytes, ct);
        if (existing != "missing")
            await File.WriteAllBytesAsync(Path.Combine(modsDir, existing == "active" ? "already-1.0.jar" : "already-1.0.jar.disabled"), depBytes, ct);
        ContentInstalledRegistry.MarkInstalled(instance.Path, "alreadyInstalledLib", "already-1.0.jar", ContentSource.Modrinth);

        const string mainUrl = "https://cdn.modrinth.com/data/mainProj/versions/v2/main-2.0.jar";
        const string depUrl = "https://cdn.modrinth.com/data/missingLib/versions/d1/missing-lib-1.0.jar";

        var batchJson = $$"""
        {
          "{{oldHash}}": {
            "id": "v2",
            "project_id": "mainProj",
            "name": "Main 2.0",
            "version_number": "2.0.0",
            "files": [
              {
                "url": "{{mainUrl}}",
                "filename": "main-2.0.jar",
                "primary": true,
                "hashes": { "sha512": "{{newHash}}" }
              }
            ],
            "dependencies": [
              { "project_id": "missingLib", "version_id": "d1", "dependency_type": "required" },
              { "project_id": "alreadyInstalledLib", "dependency_type": "required" },
              { "project_id": "mainProj", "dependency_type": "required" },
              { "project_id": "optionalAddon", "dependency_type": "optional" }
            ]
          }
        }
        """;

        var handler = new MockHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == ContentUpdateService.ModrinthUpdateEndpoint)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(batchJson, Encoding.UTF8, "application/json")
                });
            if (req.RequestUri?.AbsoluteUri == mainUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(newBytes)
                });
            if (req.RequestUri?.AbsoluteUri == depUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(depBytes)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var resolvedDepIds = new List<string>();
        var service = new ContentUpdateService(handler)
        {
            DependencyResolver = (_, dep, _, _, _) =>
            {
                resolvedDepIds.Add(dep.ProjectId);
                if (dep.ProjectId == "missingLib")
                {
                    return Task.FromResult<ModrinthVersionDownload?>(new ModrinthVersionDownload
                    {
                        Id = resolvedPin, FileName = "missing-lib-1.0.jar",
                        FileUrl = depUrl,
                        Sha512 = depHash,
                        Dependencies = new List<ModrinthDependency>()
                    });
                }
                return Task.FromResult<ModrinthVersionDownload?>(null);
            }
        };

        var updates = await service.CheckUpdatesAsync(instance, "mod", cancellationToken: ct);
        var candidate = Assert.Single(updates);
        Assert.NotNull(candidate.RequiredDependencies);
        Assert.Equal(3, candidate.RequiredDependencies!.Count); // optional excluded

        var result = await service.ApplyUpdateAsync(instance, "mod", candidate, cancellationToken: ct);
        Assert.True(result.Success, result.Error);
        Assert.Contains("missingLib", resolvedDepIds);
        Assert.Equal(existing != "active", resolvedDepIds.Contains("alreadyInstalledLib"));
        Assert.Equal(resolvedPin == "d1", File.Exists(Path.Combine(modsDir, "missing-lib-1.0.jar")));
        if (resolvedPin == "d1") Assert.Contains("missing-lib-1.0.jar", result.InstalledDependencies!);
        else Assert.Contains("missingLib", result.MissingDependencies!);
        if (existing != "active") Assert.Contains("alreadyInstalledLib", result.MissingDependencies!);
        if (existing == "active" && resolvedPin == "d1") Assert.Null(result.MissingDependencies);
    }

    [Fact]
    public async Task ModUpdate_UnresolvableRequiredDependency_ReportsMissingWithoutRollback()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldBytes = CreateMinimalZipPayload("main-old");
        var newBytes = CreateMinimalZipPayload("main-new");
        await File.WriteAllBytesAsync(Path.Combine(modsDir, "main-1.0.jar"), oldBytes, ct);

        const string mainUrl = "https://cdn.modrinth.com/data/mainProj/versions/v2/main-2.0.jar";
        var handler = new MockHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == mainUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(newBytes)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var service = new ContentUpdateService(handler)
        {
            DependencyResolver = (_, _, _, _, _) => Task.FromResult<ModrinthVersionDownload?>(null)
        };

        var candidate = new ContentUpdateCandidate(
            CurrentFilePath: Path.Combine(modsDir, "main-1.0.jar"),
            IsDisabled: false,
            ProjectId: "mainProj",
            VersionId: "v2",
            CurrentVersionName: "main-1.0.jar",
            LatestVersionNumber: "2.0.0",
            DownloadUrl: mainUrl,
            NewFileName: "main-2.0.jar",
            ExpectedSha512: Sha512Hex(newBytes),
            Source: "Modrinth",
            RequiredDependencies: new[]
            {
                new ModrinthDependency { ProjectId = "unresolvableLib", DependencyType = "required" }
            });

        var result = await service.ApplyUpdateAsync(instance, "mod", candidate, cancellationToken: ct);
        Assert.True(result.Success, result.Error);
        Assert.True(File.Exists(Path.Combine(modsDir, "main-2.0.jar")));
        Assert.Null(result.InstalledDependencies);
        Assert.NotNull(result.MissingDependencies);
        Assert.Contains("unresolvableLib", result.MissingDependencies!);
    }

    [Fact]
    public async Task ModUpdate_CancelDuringDependencyInstall_DoesNotRollbackMainMod()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        var modsDir = Path.Combine(instance.Path, "mods");

        var oldBytes = CreateMinimalZipPayload("main-old-cancel");
        var newBytes = CreateMinimalZipPayload("main-new-cancel");
        var oldPath = Path.Combine(modsDir, "main-1.0.jar");
        await File.WriteAllBytesAsync(oldPath, oldBytes, ct);

        const string mainUrl = "https://cdn.modrinth.com/data/mainProj/versions/v2/main-2.0.jar";
        var handler = new MockHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == mainUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(newBytes)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var cancelCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var service = new ContentUpdateService(handler)
        {
            DependencyResolver = (_, _, _, _, _) =>
            {
                cancelCts.Cancel();
                throw new OperationCanceledException(cancelCts.Token);
            }
        };

        var candidate = new ContentUpdateCandidate(
            CurrentFilePath: oldPath,
            IsDisabled: false,
            ProjectId: "mainProj",
            VersionId: "v2",
            CurrentVersionName: "main-1.0.jar",
            LatestVersionNumber: "2.0.0",
            DownloadUrl: mainUrl,
            NewFileName: "main-2.0.jar",
            ExpectedSha512: Sha512Hex(newBytes),
            Source: "Modrinth",
            RequiredDependencies: new[]
            {
                new ModrinthDependency { ProjectId = "cancelledLib", DependencyType = "required" }
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ApplyUpdateAsync(instance, "mod", candidate, cancelCts.Token));

        Assert.True(File.Exists(Path.Combine(modsDir, "main-2.0.jar")));
        Assert.False(File.Exists(oldPath));
        var registry = ContentInstalledRegistry.LoadMap(instance.Path);
        Assert.True(registry.TryGetValue("mainProj", out var savedName));
        Assert.Equal("main-2.0.jar", savedName);
    }

    [Fact]
    public async Task DatapackUpdate_ScansWorldFolder_UsesDatapackLoader_AndBacksUpOffTree()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);
        const string world = "MyWorld";
        var dpDir = Path.Combine(instance.Path, "saves", world, "datapacks");
        Directory.CreateDirectory(dpDir);

        var oldBytes = CreateMinimalZipPayload("dp-v1");
        var newBytes = CreateMinimalZipPayload("dp-v2");
        var oldPath = Path.Combine(dpDir, "terralith-1.0.zip");
        await File.WriteAllBytesAsync(oldPath, oldBytes, ct);
        var oldHash = Sha512Hex(oldBytes);
        var newHash = Sha512Hex(newBytes);

        const string dpUrl = "https://cdn.modrinth.com/data/dpProj/versions/v2/terralith-2.0.zip";
        var responseJson = $$"""
        {
          "{{oldHash}}": {
            "id": "v2",
            "project_id": "dpProj",
            "name": "Terralith 2.0",
            "version_number": "2.0.0",
            "files": [
              {
                "url": "{{dpUrl}}",
                "filename": "terralith-2.0.zip",
                "primary": true,
                "hashes": { "sha512": "{{newHash}}" }
              }
            ]
          }
        }
        """;

        var handler = new MockHandler((req, _) =>
        {
            if (req.RequestUri?.AbsoluteUri == ContentUpdateService.ModrinthUpdateEndpoint)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
                });
            if (req.RequestUri?.AbsoluteUri == dpUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(newBytes)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var service = new ContentUpdateService(handler);
        var updates = await service.CheckUpdatesAsync(instance, "datapack", cancellationToken: ct, world: world);
        var candidate = Assert.Single(updates);
        Assert.Contains("\"datapack\"", handler.RequestBodies[0]);

        var applied = await service.ApplyUpdateAsync(instance, "datapack", candidate, cancellationToken: ct, world: world);
        Assert.True(applied.Success, applied.Error);
        Assert.True(File.Exists(Path.Combine(dpDir, "terralith-2.0.zip")));
        Assert.False(File.Exists(oldPath));
        Assert.NotNull(applied.BackupFilePath);
        Assert.Contains(Path.Combine(".zenith_backups", "saves", world, "datapacks"), applied.BackupFilePath!);

        var registry = ContentInstalledRegistry.LoadMap(instance.Path);
        Assert.True(registry.TryGetValue($"world:{Uri.EscapeDataString(world)}:dpProj", out var saved));
        Assert.Equal("terralith-2.0.zip", saved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("..")]
    public async Task DatapackUpdate_RejectsInvalidWorldName(string badWorld)
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);

        var handler = new MockHandler((_, _) => throw new InvalidOperationException("HTTP must not be called"));
        var service = new ContentUpdateService(handler);

        var updates = await service.CheckUpdatesAsync(instance, "datapack", cancellationToken: ct, world: badWorld);
        Assert.Empty(updates);

        var applied = await service.ApplyUpdateAsync(
            instance,
            "datapack",
            new ContentUpdateCandidate(
                CurrentFilePath: "",
                IsDisabled: false,
                ProjectId: "dpProj",
                VersionId: "v2",
                CurrentVersionName: "dp.zip",
                LatestVersionNumber: "2.0",
                DownloadUrl: "https://cdn.modrinth.com/dp.zip",
                NewFileName: "dp.zip",
                ExpectedSha512: null,
                Source: "Modrinth"),
            cancellationToken: ct,
            world: badWorld);
        Assert.False(applied.Success);
    }

    [Fact]
    public async Task DatapackUpdate_CurseForgeRegistry_IsWorldScoped()
    {
        using var scope = new TempAppDataScope();
        var ct = TestContext.Current.CancellationToken;
        var instance = CreateInstance(scope.Dir);

        var worldADp = Path.Combine(instance.Path, "saves", "WorldA", "datapacks");
        var worldBDp = Path.Combine(instance.Path, "saves", "WorldB", "datapacks");
        Directory.CreateDirectory(worldADp);
        Directory.CreateDirectory(worldBDp);

        var dpBytes = CreateMinimalZipPayload("cf-dp-1");
        await File.WriteAllBytesAsync(Path.Combine(worldADp, "cf-dp-1.0.zip"), dpBytes, ct);
        await File.WriteAllBytesAsync(Path.Combine(worldBDp, "cf-dp-1.0.zip"), dpBytes, ct);
        ContentInstalledRegistry.MarkInstalled(instance.Path, "777888", "cf-dp-1.0.zip", ContentSource.CurseForge, world: "WorldA");

        var providerCalls = 0;
        var handler = new MockHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        }));

        var service = new ContentUpdateService(handler)
        {
            CurseForgeFingerprintMatcher = (_, _) => Task.FromResult(new Dictionary<uint, (long, long, string)>()),
            CurseForgeVersionsProvider = (_, _) =>
            {
                providerCalls++;
                return Task.FromResult(new List<ModrinthProjectVersion>
                {
                    new()
                    {
                        Id = "9002",
                        VersionNumber = "2.0.0",
                        DatePublished = DateTime.UtcNow,
                        GameVersions = new[] { "1.21.1" },
                        Files = new List<ModrinthVersionFile>
                        {
                            new()
                            {
                                Filename = "cf-dp-2.0.zip",
                                Url = "https://edge.forgecdn.net/files/9002/cf-dp-2.0.zip",
                                IsPrimary = true
                            }
                        }
                    }
                });
            }
        };

        var worldBUpdates = await service.CheckUpdatesAsync(instance, "datapack", cancellationToken: ct, world: "WorldB");
        Assert.Empty(worldBUpdates);
        Assert.Equal(0, providerCalls);

        var worldAUpdates = await service.CheckUpdatesAsync(instance, "datapack", cancellationToken: ct, world: "WorldA");
        var candidate = Assert.Single(worldAUpdates);
        Assert.Equal("cf-777888", candidate.ProjectId);
        Assert.Equal(1, providerCalls);
    }

    [Fact]
    public async Task CurseForgeMemoryCache_ReusesWithinTtl_BypassesCustomKey_AndClears()
    {
        var ct = TestContext.Current.CancellationToken;
        var previousBase = CurseForgeApiService.ApiBaseUrl;
        CurseForgeApiService.ClearMemoryCache();

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var prefix = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1/";

        int filesHits = 0;
        int detailsHits = 0;
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(serverCts.Token);
                if (line == null) continue;
                var path = line.Split(' ')[1].Split('?')[0];
                while (await reader.ReadLineAsync(serverCts.Token) is { Length: > 0 }) { }
                string payload;
                var status = path.Contains("/503/", StringComparison.Ordinal) ? "503 Service Unavailable" : "200 OK";
                if (path.Contains("/503/", StringComparison.Ordinal) || path.Contains("/204/", StringComparison.Ordinal))
                    payload = """{"data":[]}""";
                else if (path.EndsWith("/files", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref filesHits);
                    payload = """
                    {
                      "data": [
                        {
                          "id": 42,
                          "displayName": "CacheTest 1.0",
                          "fileName": "cachetest-1.0.jar",
                          "downloadUrl": "https://edge.forgecdn.net/files/42/cachetest-1.0.jar",
                          "gameVersions": ["1.21.1", "Fabric"],
                          "fileDate": "2025-01-01T00:00:00Z",
                          "releaseType": 1,
                          "hashes": []
                        }
                      ]
                    }
                    """;
                }
                else if (path.EndsWith("/description", StringComparison.OrdinalIgnoreCase))
                {
                    payload = """{ "data": "<p>cached description</p>" }""";
                }
                else
                {
                    Interlocked.Increment(ref detailsHits);
                    payload = """
                    {
                      "data": {
                        "id": 9876,
                        "slug": "cache-test",
                        "name": "Cache Test",
                        "summary": "Summary",
                        "downloadCount": 100
                      }
                    }
                    """;
                }

                var bytes = Encoding.UTF8.GetBytes(payload);
                var headers = $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), serverCts.Token);
                await stream.WriteAsync(bytes, serverCts.Token);
            }
        }, serverCts.Token);

        var prevLoopback = CurseForgeApiService.AllowLoopbackForTests;
        CurseForgeApiService.AllowLoopbackForTests = true;
        try
        {
            CurseForgeApiService.ApiBaseUrl = prefix.TrimEnd('/');

            var pack = new InstanceModel { ModpackId = "204", ModpackSource = ContentSource.CurseForge, ModpackVersion = "1.0" };
            Assert.Null(await ModpackUpdateService.CheckForUpdateAsync(pack, ct: ct));
            pack.ModpackId = "503";
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => ModpackUpdateService.CheckForUpdateAsync(pack, ct: ct));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);

            var v1 = await CurseForgeApiService.GetProjectVersionsAsync("9876", apiKey: null, token: ct);
            var v2 = await CurseForgeApiService.GetProjectVersionsAsync("9876", apiKey: null, token: ct);
            Assert.Single(v1);
            Assert.Single(v2);
            Assert.Equal(1, filesHits);

            // Custom apiKey bypasses memory cache
            var v3 = await CurseForgeApiService.GetProjectVersionsAsync("9876", apiKey: "custom-key", token: ct);
            Assert.Single(v3);
            Assert.Equal(2, filesHits);

            var d1 = await CurseForgeApiService.GetFullProjectAsync("9876", apiKey: null, token: ct);
            var d2 = await CurseForgeApiService.GetFullProjectAsync("9876", apiKey: null, token: ct);
            Assert.NotNull(d1);
            Assert.NotNull(d2);
            Assert.Equal(1, detailsHits);

            CurseForgeApiService.ClearMemoryCache();
            var d3 = await CurseForgeApiService.GetFullProjectAsync("9876", apiKey: null, token: ct);
            Assert.NotNull(d3);
            Assert.Equal(2, detailsHits);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            CurseForgeApiService.ApiBaseUrl = previousBase;
            CurseForgeApiService.AllowLoopbackForTests = prevLoopback;
            CurseForgeApiService.ClearMemoryCache();
            try { await serverTask; } catch { }
        }
    }
}
