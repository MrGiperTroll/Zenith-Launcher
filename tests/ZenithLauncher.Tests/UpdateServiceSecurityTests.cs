using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;

namespace ZenithLauncher.Tests;

public class UpdateServiceSecurityTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Theory]
    [InlineData("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset-2e65be/12345/ZenithLauncher_Setup_v1.3.3.exe", true)]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1346466204/6de58f0a-24fb-4109-ad62-ab1f9fe54fef?sp=r", true)]
    [InlineData("https://github-releases.githubusercontent.com/1346466204/ZenithLauncher_Setup_v1.3.3.exe", true)]
    [InlineData("http://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("http://release-assets.githubusercontent.com/github-production-release-asset/123/file.exe", false)]
    [InlineData("https://evil-release-assets.githubusercontent.com/file.exe", false)]
    [InlineData("https://github.com/OtherUser/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("https://evil.example.com/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/../evil.exe", false)]
    [InlineData("", false)]
    public void IsTrustedDownloadUrl_EnforcesStrictGitHubAllowlist(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsTrustedDownloadUrl(url));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_PrimaryApiPathReturnsSetupUrl()
    {
        const string json = """
            {
              "tag_name": "v9.9.9",
              "body": "Release notes",
              "assets": [
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/SHA256SUMS.txt"
                },
                {
                  "name": "ZenithLauncher_Setup_v9.9.9.exe",
                  "browser_download_url": "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe"
                }
              ]
            }
            """;

        using var http = new HttpClient(new StubHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
            RequestMessage = req
        }));

        var svc = new GitHubUpdateService(http);
        var outcome = await svc.CheckForUpdatesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateCheckStatus.Available, outcome.Status);
        Assert.NotNull(outcome.Release);
        Assert.Equal("v9.9.9", outcome.Release!.Version);
        Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe", outcome.Release.DownloadUrl);
        Assert.True(outcome.Release.IsNewerThanCurrent);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_FallsBackToReleasesLatestOnRateLimit()
    {
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri ?? "";
            if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { RequestMessage = req };

            if (url.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                var redirectedReq = new HttpRequestMessage(HttpMethod.Get, "https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v9.8.7");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = redirectedReq
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }));

        var svc = new GitHubUpdateService(http);
        var outcome = await svc.CheckForUpdatesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateCheckStatus.Available, outcome.Status);
        Assert.NotNull(outcome.Release);
        Assert.Equal("v9.8.7", outcome.Release!.Version);
        Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.8.7/ZenithLauncher_Setup_v9.8.7.exe", outcome.Release.DownloadUrl);
    }

    [Fact]
    public void TryParseExpectedSha256_HandlesBuildInstallerFormatBomUppercaseAndBinaryPrefix()
    {
        var hashLower = "d4698c22d355b93fbb1043805a1038fedf0c4e8f00c57749a51b6fd8e4f98baf";
        var hashUpper = hashLower.ToUpperInvariant();
        const string fileName = "ZenithLauncher_Setup_v1.3.4.exe";

        // Exact Build-Installer.ps1 format (UTF-8 no BOM, lowercase, two spaces)
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256($"{hashLower}  {fileName}\n", fileName));

        // UTF-8 with BOM (\uFEFF) at start of line
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256($"\uFEFF{hashUpper}  *{fileName}\r\n", fileName));

        // Relative path prefix + tab separator
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256($"{hashUpper}\t.\\{fileName}\n", fileName));

        // UTF-8 BOM raw bytes
        var utf8BomBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble();
        var utf8Payload = Combine(utf8BomBytes, Encoding.UTF8.GetBytes($"{hashLower}  {fileName}\n"));
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256(GitHubUpdateService.DecodeChecksumText(utf8Payload), fileName));

        // UTF-16LE BOM raw bytes (PowerShell Out-File / > default in PS 5.1)
        var utf16LeBytes = Combine(Encoding.Unicode.GetPreamble(), Encoding.Unicode.GetBytes($"{hashUpper}  {fileName}\r\n"));
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256(GitHubUpdateService.DecodeChecksumText(utf16LeBytes), fileName));

        // UTF-16BE BOM raw bytes
        var utf16BeBytes = Combine(Encoding.BigEndianUnicode.GetPreamble(), Encoding.BigEndianUnicode.GetBytes($"{hashLower} *{fileName}\n"));
        Assert.Equal(hashLower, GitHubUpdateService.TryParseExpectedSha256(GitHubUpdateService.DecodeChecksumText(utf16BeBytes), fileName));
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("no-pin", false)]
    [InlineData("authenticode-valid", true)]
    [InlineData("not-genuinely-unsigned", false)]
    [InlineData("foreign-key", false)]
    [InlineData("changed-payload-and-checksum", false)]
    [InlineData("wrong-version", false)]
    [InlineData("wrong-repository", false)]
    [InlineData("expired", false)]
    [InlineData("no-signature", false)]
    [InlineData("oversized-signature", false)]
    public async Task DownloadAndApplyAsync_ProjectSignaturesRequirePinnedPublisherAndGenuineUnsignedStatus(
        string scenario, bool expected)
    {
        const string release = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9";
        const string asset = "ZenithLauncher_Setup_v9.9.9.exe";
        var original = "original installer fixture"u8.ToArray();
        var payload = scenario == "changed-payload-and-checksum" ? "tampered installer fixture"u8.ToArray() : original;
        var digest = Convert.ToHexStringLower(SHA256.HashData(original));
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var manifest = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            repository = scenario == "wrong-repository" ? "Other/Zenith-Launcher" : SignedUpdateManifest.Repository,
            version = scenario == "wrong-version" ? "9.9.8" : "9.9.9",
            asset, length = original.Length, sha256 = digest, issuedAt = "2026-12-30T14:00:00Z",
            expiresAt = scenario == "expired" ? "2026-12-30T14:59:59Z" : "2027-01-01T14:00:00Z"
        });
        using var pinned = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signer = scenario == "foreign-key" ? foreign : pinned;
        var signature = signer.SignData(manifest, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (scenario == "oversized-signature") signature = [.. signature, 0];
        var requests = new List<string>();
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requests.Add(url);
            HttpContent? content = url switch
            {
                release + "/SHA256SUMS.txt" => new StringContent($"{expectedHash}  {asset}\n"),
                release + "/" + asset => new ByteArrayContent(payload),
                release + "/UpdateManifest.json" => new ByteArrayContent(manifest),
                release + "/UpdateManifest.sig" when scenario != "no-signature" => new ByteArrayContent(signature),
                _ => null
            };
            return content == null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req }
                : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = req, Content = content };
        }));
        ProcessStartInfo? started = null;
        int unsignedChecks = 0;
        var service = new GitHubUpdateService(http, http, psi => started = psi, () => true,
            (_, _) => Task.FromResult(scenario == "authenticode-valid"),
            projectUpdatePublicKey: scenario == "no-pin" ? [] : pinned.ExportSubjectPublicKeyInfo(),
            bothGenuinelyUnsigned: (_, _) =>
            {
                unsignedChecks++;
                return Task.FromResult(scenario != "not-genuinely-unsigned");
            },
            utcNow: () => new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero));
        try
        {
            var result = await service.DownloadAndApplyAsync(new UpdateCheckResult("v9.9.9", $"{release}/{asset}", "", true),
                TestContext.Current.CancellationToken);
            Assert.Equal(expected, result);
            Assert.Equal(expected, started != null);
            Assert.Equal(expected ? UpdateFailureKind.None : UpdateFailureKind.PublisherNotVerified, service.LastFailureKind);
            if (scenario is "no-pin" or "authenticode-valid")
                Assert.Equal(0, unsignedChecks);
            if (scenario is "no-pin" or "authenticode-valid" or "not-genuinely-unsigned")
                Assert.DoesNotContain($"{release}/UpdateManifest.json", requests);
        }
        finally { CleanupStartedTempFiles(started); }
    }

    private static readonly string ExpectedPowerShellPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    [Fact]
    public async Task DownloadAndApplyAsync_AllowsReleaseAssetsRedirectHostAndUtf8BomChecksums()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/SHA256SUMS.txt";
        var payload = "REAL-RELEASE-ASSET-PAYLOAD"u8.ToArray();
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        var sumsBytes = Combine(new UTF8Encoding(true).GetPreamble(), Encoding.UTF8.GetBytes($"{expectedHash.ToUpperInvariant()}  ZenithLauncher_Setup_v9.9.9.exe\n"));

        ProcessStartInfo? started = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri;
            if (url == sumsUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(sumsBytes),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://release-assets.githubusercontent.com/github-production-release-asset/1346466204/sums-guid")
                };
            }
            if (url == exeUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://release-assets.githubusercontent.com/github-production-release-asset/1346466204/exe-guid")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }));

        var svc = new GitHubUpdateService(http, http, psi => started = psi, () => true, (_, _) => Task.FromResult(true));
        try
        {
            var ok = await svc.DownloadAndApplyAsync(
                new UpdateCheckResult("v9.9.9", exeUrl, "", true),
                TestContext.Current.CancellationToken);

            Assert.True(ok);
            Assert.Equal(UpdateFailureKind.None, svc.LastFailureKind);
            Assert.NotNull(started);
        }
        finally
        {
            CleanupStartedTempFiles(started);
        }
    }

    [Fact]
    public async Task DownloadAndApplyAsync_RejectsUntrustedUrlWithoutHttpCalls()
    {
        int httpCalls = 0;
        ProcessStartInfo? started = null;
        using var http = new HttpClient(new StubHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        var svc = new GitHubUpdateService(http, http, psi => started = psi, () => true, (_, _) => Task.FromResult(true));
        var ok = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v9.9.8", "https://evil.example.com/ZenithLauncher_Setup_v9.9.8.exe", "", true),
            TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Equal(UpdateFailureKind.UntrustedUrl, svc.LastFailureKind);
        Assert.Equal(0, httpCalls);
        Assert.Null(started);
    }

    [Fact]
    public async Task DownloadAndApplyAsync_DeletesTempInstallerOnSha256Mismatch()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.8/ZenithLauncher_Setup_v9.9.8.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.8/SHA256SUMS.txt";
        var payload = "FAKE-INSTALLER-PAYLOAD"u8.ToArray();
        var wrongHash = new string('a', 64);

        ProcessStartInfo? started = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri;
            if (url == sumsUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{wrongHash}  ZenithLauncher_Setup_v9.9.8.exe\n", Encoding.UTF8, "text/plain"),
                    RequestMessage = req
                };
            }
            if (url == exeUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload),
                    RequestMessage = req
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }));

        var beforeTempFiles = new HashSet<string>(Directory.GetFiles(Path.GetTempPath(), "Zenith_Setup_9.9.8_*.exe"), StringComparer.OrdinalIgnoreCase);

        var svc = new GitHubUpdateService(http, http, psi => started = psi, () => true, (_, _) => Task.FromResult(true));
        var ok = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v9.9.8", exeUrl, "", true),
            TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Equal(UpdateFailureKind.ChecksumMismatch, svc.LastFailureKind);
        Assert.Null(started);

        var afterTempFiles = Directory.GetFiles(Path.GetTempPath(), "Zenith_Setup_9.9.8_*.exe");
        foreach (var file in afterTempFiles)
            Assert.Contains(file, beforeTempFiles);
    }

    [Fact]
    public async Task DownloadAndApplyAsync_VerifiesSha256AndUsesSafeArgumentListWithoutCmdInjection()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.8/ZenithLauncher_Setup_v9.9.8.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.8/SHA256SUMS.txt";
        var payload = "VERIFIED-INSTALLER-BYTES-12345"u8.ToArray();
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));

        ProcessStartInfo? started = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri;
            if (url == sumsUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  ZenithLauncher_Setup_v9.9.8.exe\n", Encoding.UTF8, "text/plain"),
                    RequestMessage = req
                };
            }
            if (url == exeUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload),
                    RequestMessage = req
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }));

        var svc = new GitHubUpdateService(http, http, psi => started = psi, () => true, (_, _) => Task.FromResult(true));
        try
        {
            var ok = await svc.DownloadAndApplyAsync(
                new UpdateCheckResult("v9.9.8", exeUrl, "", true),
                TestContext.Current.CancellationToken);

            Assert.True(ok);
            Assert.NotNull(started);
            Assert.Equal(ExpectedPowerShellPath, started!.FileName);
            Assert.Equal(string.Empty, started.Arguments);
            Assert.Contains("-NoProfile", started.ArgumentList);
            Assert.Contains("-WindowStyle", started.ArgumentList);
            Assert.Contains("Hidden", started.ArgumentList);
            Assert.Contains("-ExecutionPolicy", started.ArgumentList);
            Assert.Contains("Bypass", started.ArgumentList);
            Assert.Contains("-File", started.ArgumentList);
            Assert.Contains("-InstallerPath", started.ArgumentList);

            var scriptIdx = started.ArgumentList.IndexOf("-File");
            var scriptPath = started.ArgumentList[scriptIdx + 1];
            Assert.EndsWith(".ps1", scriptPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(scriptPath));

            var instIdx = started.ArgumentList.IndexOf("-InstallerPath");
            var installerPath = started.ArgumentList[instIdx + 1];
            Assert.True(File.Exists(installerPath));
            var scriptText = await File.ReadAllTextAsync(scriptPath, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(installerPath, scriptText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"/DIR=\"\"$InstallDir\"\"\"", scriptText, StringComparison.Ordinal);
        }
        finally
        {
            CleanupStartedTempFiles(started);
        }
    }

    [Fact]
    public async Task DownloadAndApplyAsync_CleansUpTempFilesAndSetsLaunchFailedWhenProcessStartThrows()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/SHA256SUMS.txt";
        var payload = "LAUNCH-FAIL-PAYLOAD"u8.ToArray();
        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));

        string? seenScript = null;
        string? seenInstaller = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri;
            if (url == sumsUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{expectedHash}  ZenithLauncher_Setup_v9.9.9.exe\n"), RequestMessage = req };
            if (url == exeUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload), RequestMessage = req };
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = req };
        }));

        var svc = new GitHubUpdateService(http, http, psi =>
        {
            seenScript = psi.ArgumentList[psi.ArgumentList.IndexOf("-File") + 1];
            seenInstaller = psi.ArgumentList[psi.ArgumentList.IndexOf("-InstallerPath") + 1];
            throw new InvalidOperationException("Simulated start failure");
        }, () => true, (_, _) => Task.FromResult(true));

        var ok = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v9.9.9", exeUrl, "", true),
            TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Equal(UpdateFailureKind.LaunchFailed, svc.LastFailureKind);
        Assert.NotNull(seenScript);
        Assert.NotNull(seenInstaller);
        Assert.False(File.Exists(seenScript!));
        Assert.False(File.Exists(seenInstaller!));
    }

    [Fact]
    public void BuildUpdaterProcessStartInfo_PreservesSpacesCyrillicAndMetacharactersVerbatim()
    {
        const string trickyDir = @"C:\Users\Иван Иванов\AppData\Local\Zenith Launcher &^!%)";
        const string trickyExe = @"C:\Users\Иван Иванов\AppData\Local\Zenith Launcher &^!%)\Zenith Launcher.exe";
        const string trickyInstaller = @"C:\Users\Иван Иванов\AppData\Local\Temp\Zenith_Setup &^!%.exe";
        const string helperScript = @"C:\Users\Иван Иванов\AppData\Local\Temp\zenith_updater.ps1";

        var psi = GitHubUpdateService.BuildUpdaterProcessStartInfo(helperScript, 4242, trickyInstaller, trickyDir, trickyExe);

        Assert.Equal(ExpectedPowerShellPath, psi.FileName);
        Assert.Equal(string.Empty, psi.Arguments);
        Assert.Contains("-NoProfile", psi.ArgumentList);
        Assert.Contains("-WindowStyle", psi.ArgumentList);
        Assert.Contains("Hidden", psi.ArgumentList);
        Assert.Contains("-ExecutionPolicy", psi.ArgumentList);
        Assert.Contains("Bypass", psi.ArgumentList);
        Assert.Contains(trickyDir, psi.ArgumentList);
        Assert.Contains(trickyExe, psi.ArgumentList);
        Assert.Contains(trickyInstaller, psi.ArgumentList);
        Assert.Contains("4242", psi.ArgumentList);
        Assert.Contains("\"/DIR=\"\"$InstallDir\"\"\"", GitHubUpdateService.UpdaterHelperScriptBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnregisteredCopiesNeverDownloadAnInstaller()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("No transfer expected.")));
        var service = new GitHubUpdateService(http, http, _ => throw new InvalidOperationException("No process expected."), () => false);
        Assert.True(service.RequiresManualInstall);
        Assert.False(await service.DownloadAndApplyAsync(TestRelease, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.ManualUpdateRequired, service.LastFailureKind);
    }

    private static readonly UpdateCheckResult TestRelease = new("v9.9.9",
        "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v9.9.9/ZenithLauncher_Setup_v9.9.9.exe", "", true);

    [Fact]
    public async Task MatchingReleaseChecksumDoesNotOverridePublisherRejection()
    {
        var payload = "not a signed executable"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(payload));
        using var http = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsolutePath.EndsWith(".exe", StringComparison.Ordinal)
                ? new ByteArrayContent(payload) : new StringContent($"{hash}  ZenithLauncher_Setup_v9.9.9.exe"),
            RequestMessage = request
        }));
        string? checkedPath = null;
        var started = false;
        var service = new GitHubUpdateService(http, http, _ => started = true, () => true,
            (path, _) => { checkedPath = path; return Task.FromResult(false); }, projectUpdatePublicKey: []);
        Assert.False(await service.DownloadAndApplyAsync(TestRelease, TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.PublisherNotVerified, service.LastFailureKind);
        Assert.NotNull(checkedPath);
        Assert.False(File.Exists(checkedPath));
        Assert.False(started);
    }

    private sealed class NoBodyStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task ChecksumBodyStallExpiresWithoutCallerCancellation()
    {
        using var http = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new NoBodyStream()), RequestMessage = request
        }));
        var service = new GitHubUpdateService(http, http, _ => throw new InvalidOperationException(),
            () => true, downloadDeadline: TimeSpan.FromMilliseconds(120));
        Assert.False(await service.DownloadAndApplyAsync(TestRelease, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.NetworkError, service.LastFailureKind);
    }

    private static byte[] Combine(byte[] first, byte[] second)
    {
        var combined = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, combined, 0, first.Length);
        Buffer.BlockCopy(second, 0, combined, first.Length, second.Length);
        return combined;
    }

    private static void CleanupStartedTempFiles(ProcessStartInfo? started)
    {
        if (started == null) return;
        var sIdx = started.ArgumentList.IndexOf("-File");
        if (sIdx >= 0 && File.Exists(started.ArgumentList[sIdx + 1])) File.Delete(started.ArgumentList[sIdx + 1]);
        var iIdx = started.ArgumentList.IndexOf("-InstallerPath");
        if (iIdx >= 0 && File.Exists(started.ArgumentList[iIdx + 1])) File.Delete(started.ArgumentList[iIdx + 1]);
    }
}
