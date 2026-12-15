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
    [InlineData("http://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("https://github.com/OtherUser/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("https://evil.example.com/ZenithLauncher_Setup_v1.3.3.exe", false)]
    [InlineData("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/../evil.exe", false)]
    [InlineData("", false)]
    public void IsTrustedDownloadUrl_EnforcesStrictGitHubAllowlist(string url, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsTrustedDownloadUrl(url));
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

        var svc = new GitHubUpdateService(http, http, psi => started = psi);
        var ok = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v1.3.3", "https://evil.example.com/ZenithLauncher_Setup_v1.3.3.exe", "", true),
            TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Equal(0, httpCalls);
        Assert.Null(started);
    }

    [Fact]
    public async Task DownloadAndApplyAsync_DeletesTempInstallerOnSha256Mismatch()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/SHA256SUMS.txt";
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
                    Content = new StringContent($"{wrongHash}  ZenithLauncher_Setup_v1.3.3.exe\n", Encoding.UTF8, "text/plain"),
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

        var beforeTempFiles = new HashSet<string>(Directory.GetFiles(Path.GetTempPath(), "Zenith_Setup_1.3.3_*.exe"), StringComparer.OrdinalIgnoreCase);

        var svc = new GitHubUpdateService(http, http, psi => started = psi);
        var ok = await svc.DownloadAndApplyAsync(
            new UpdateCheckResult("v1.3.3", exeUrl, "", true),
            TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Null(started);

        var afterTempFiles = Directory.GetFiles(Path.GetTempPath(), "Zenith_Setup_1.3.3_*.exe");
        foreach (var file in afterTempFiles)
            Assert.Contains(file, beforeTempFiles);
    }

    [Fact]
    public async Task DownloadAndApplyAsync_VerifiesSha256AndUsesSafeArgumentListWithoutCmdInjection()
    {
        const string exeUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/ZenithLauncher_Setup_v1.3.3.exe";
        const string sumsUrl = "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.3/SHA256SUMS.txt";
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
                    Content = new StringContent($"{expectedHash}  ZenithLauncher_Setup_v1.3.3.exe\n", Encoding.UTF8, "text/plain"),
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

        var svc = new GitHubUpdateService(http, http, psi => started = psi);
        try
        {
            var ok = await svc.DownloadAndApplyAsync(
                new UpdateCheckResult("v1.3.3", exeUrl, "", true),
                TestContext.Current.CancellationToken);

            Assert.True(ok);
            Assert.NotNull(started);
            Assert.Equal("powershell.exe", started!.FileName);
            Assert.Equal(string.Empty, started.Arguments);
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

            // Cleanup temp files created during test
            File.Delete(scriptPath);
            File.Delete(installerPath);
        }
        catch
        {
            if (started != null)
            {
                var sIdx = started.ArgumentList.IndexOf("-File");
                if (sIdx >= 0 && File.Exists(started.ArgumentList[sIdx + 1])) File.Delete(started.ArgumentList[sIdx + 1]);
                var iIdx = started.ArgumentList.IndexOf("-InstallerPath");
                if (iIdx >= 0 && File.Exists(started.ArgumentList[iIdx + 1])) File.Delete(started.ArgumentList[iIdx + 1]);
            }
            throw;
        }
    }

    [Fact]
    public void BuildUpdaterProcessStartInfo_PreservesCmdMetacharactersVerbatimInArgumentList()
    {
        const string trickyDir = @"C:\Users\A&B %TEMP% ^!)\Zenith";
        const string trickyExe = @"C:\Users\A&B %TEMP% ^!)\Zenith\Zenith Launcher.exe";
        const string trickyInstaller = @"C:\Temp\Zenith_Setup &^!%.exe";
        const string helperScript = @"C:\Temp\zenith_updater.ps1";

        var psi = GitHubUpdateService.BuildUpdaterProcessStartInfo(helperScript, 4242, trickyInstaller, trickyDir, trickyExe);

        Assert.Equal("powershell.exe", psi.FileName);
        Assert.Equal(string.Empty, psi.Arguments);
        Assert.Contains(trickyDir, psi.ArgumentList);
        Assert.Contains(trickyExe, psi.ArgumentList);
        Assert.Contains(trickyInstaller, psi.ArgumentList);
        Assert.Contains("4242", psi.ArgumentList);
    }
}
