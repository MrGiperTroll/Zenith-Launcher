using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;
using System.Linq;
using ZenithLauncher.Common.Utils;
using ZenithLauncher.Converters;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Theming;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class ShellWaveTests
{
    private sealed class Handler(string input) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (input == "offline") throw new HttpRequestException();
            if (input == "timeout") throw new TaskCanceledException();
            return Task.FromResult(new HttpResponseMessage(input == "http" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                { Content = new StringContent(input) });
        }
    }

    [Theory]
    [InlineData("offline", UpdateCheckStatus.NetworkError)]
    [InlineData("timeout", UpdateCheckStatus.Timeout)]
    [InlineData("http", UpdateCheckStatus.HttpError)]
    [InlineData("{}", UpdateCheckStatus.InvalidResponse)]
    [InlineData("not json", UpdateCheckStatus.InvalidResponse)]
    [InlineData("{\"tag_name\":\"broken\"}", UpdateCheckStatus.InvalidResponse)]
    [InlineData("{\"tag_name\":\"v0.0.1\"}", UpdateCheckStatus.UpToDate)]
    [InlineData("{\"tag_name\":\"v999.0.0\"}", UpdateCheckStatus.Available)]
    public async Task ReleaseStatusIsExplicit(string input, UpdateCheckStatus expected)
    {
        using var scope = new TempAppDataScope();
        using var http = new HttpClient(new Handler(input));
        var result = await new GitHubUpdateService(http).CheckForUpdatesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected is UpdateCheckStatus.Available or UpdateCheckStatus.UpToDate, result.Release != null);
    }

    [Theory]
    [InlineData(403, "MrGiperTroll/Zenith-Launcher/releases/tag/v999.0.0", UpdateCheckStatus.Available)]
    [InlineData(429, "MrGiperTroll/Zenith-Launcher/releases/tag/v0.0.1", UpdateCheckStatus.UpToDate)]
    [InlineData(403, "other/Zenith-Launcher/releases/tag/v999.0.0", UpdateCheckStatus.InvalidResponse)]
    [InlineData(429, "MrGiperTroll/Zenith-Launcher/releases/tag/v1.2.3-beta", UpdateCheckStatus.InvalidResponse)]
    public async Task RateLimitUsesVerifiedReleaseRedirect(int status, string path, UpdateCheckStatus expected)
    {
        using var scope = new TempAppDataScope();
        using var final = new HttpRequestMessage(HttpMethod.Get, "https://github.com/" + path);
        using var http = new HttpClient(new ContentIntegrityTests.Handler(request =>
        {
            Assert.Equal("ZenithLauncher", request.Headers.UserAgent.ToString());
            if (request.RequestUri!.Host == "api.github.com") return new((HttpStatusCode)status);
            Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/latest", request.RequestUri.AbsoluteUri);
            return new(HttpStatusCode.OK) { RequestMessage = final };
        }));
        var result = await new GitHubUpdateService(http).CheckForUpdatesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Status);
        if (expected == UpdateCheckStatus.Available)
            Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v999.0.0/ZenithLauncher_Setup_v999.0.0.exe", result.Release?.DownloadUrl);
    }

    [Fact]
    public async Task CallerCancellationIsNotATimeout()
    {
        using var http = new HttpClient(new Handler("{}"));
        await Assert.ThrowsAnyAsync<System.OperationCanceledException>(() =>
            new GitHubUpdateService(http).CheckForUpdatesAsync(new CancellationToken(true)));
    }

    [AvaloniaFact]
    public void EnterAndSpaceBelongToFocusedControl()
    {
        var window = new Window();
        foreach (var key in new[] { Key.Space, Key.Enter })
        {
            var args = new KeyEventArgs { Key = key, Source = window };
            Assert.True(MainWindow.IsLaunchKey(args, window, window));
            foreach (var input in new Control[] { new Button(), new TextBox(), new CheckBox(), new ComboBox(), new ListBox() })
                Assert.False(MainWindow.IsLaunchKey(args, input, window));
            args.Source = new Button();
            Assert.False(MainWindow.IsLaunchKey(args, null, window));
        }
        window.Close();
    }

    [AvaloniaFact]
    public void ActiveConverterBrushAndMarkdownTrackThemeWithoutRebinding()
    {
        using var scope = new TempAppDataScope();
        ZenithTheme.Apply(new LauncherConfigData { SimpleAccentColor = "#8B5CF6", AccentColor = "#8B5CF6" });
        var live = Assert.IsAssignableFrom<ISolidColorBrush>(new BoolToBorderBrushConverter()
            .Convert(true, typeof(IBrush), null, CultureInfo.InvariantCulture));
        var tag = Assert.IsAssignableFrom<ISolidColorBrush>(ContentBrowserConverters.TagBackground
            .Convert(true, typeof(IBrush), null, CultureInfo.InvariantCulture));
        var text = new MarkdownParagraphControl { Spans = [new MarkdownSpan { Text = "link", LinkUrl = "https://example.org" }] };
        var window = new Window { Content = text };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var run = text.Inlines!.Single();
            Assert.Equal(Color.Parse("#8B5CF6"), live.Color);
            ZenithTheme.Apply(new LauncherConfigData { SimpleAccentColor = "#10B981", AccentColor = "#10B981" });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.Parse("#10B981"), live.Color);
            Assert.Equal(live.Color, tag.Color);
            Assert.Equal(live.Color, Assert.IsAssignableFrom<ISolidColorBrush>(run.Foreground).Color);
        }
        finally { window.Close(); }
    }
}
