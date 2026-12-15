using System;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class UpdateReleaseNotesSanitizerTests
{
    [Fact]
    public void SanitizeReleaseNotes_StripsGitHubDownloadBadgeHtmlAndPreservesMarkdownLists()
    {
        const string body = """
            <p>
              <a href="https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.2.0/ZenithLauncher_Setup_v1.2.0.exe"><img src="https://raw.githubusercontent.com/MrGiperTroll/Zenith-Launcher/main/docs/assets/download-windows.svg" width="264" alt="Download Zenith Launcher for Windows"/></a>
            </p>

            Checksums are in `SHA256SUMS.txt` below.

            - **Search Modrinth and CurseForge in one catalog:** Browse mods and packs.
            - **1-click content updates:** Check for updates &amp; upgrade installed mods.
            """;

        var sanitized = UpdateNotificationViewModel.SanitizeReleaseNotes(body);

        Assert.DoesNotContain("<p>", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<a ", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("&amp;", sanitized, StringComparison.Ordinal);
        Assert.Contains("Checksums are in `SHA256SUMS.txt` below.", sanitized, StringComparison.Ordinal);
        Assert.Contains("- **Search Modrinth and CurseForge in one catalog:** Browse mods and packs.", sanitized, StringComparison.Ordinal);
        Assert.Contains("- **1-click content updates:** Check for updates & upgrade installed mods.", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeReleaseNotes_HandlesInlineHtmlEntitiesBreaksAndEmptyLines()
    {
        const string raw = """
            <!-- internal comment -->
            <p>First line<br/>Second &quot;quoted&quot; line &mdash; fast &amp; clean</p>


            <div><a href="https://example.com">Release page</a></div>
            <ul>
              <li>Item &lt;1&gt;</li>
              <li>Item&nbsp;2</li>
            </ul>
            """;

        var sanitized = UpdateNotificationViewModel.SanitizeReleaseNotes(raw);

        Assert.DoesNotContain("<!--", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("<p>", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<br", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<div", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<ul", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<li", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("First line", sanitized, StringComparison.Ordinal);
        Assert.Contains("Second \"quoted\" line — fast & clean", sanitized, StringComparison.Ordinal);
        Assert.Contains("Release page", sanitized, StringComparison.Ordinal);
        Assert.Contains("- Item <1>", sanitized, StringComparison.Ordinal);
        Assert.Contains("- Item 2", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.NewLine + Environment.NewLine + Environment.NewLine, sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateNotificationViewModel_SanitizesReleaseNotesForDisplay()
    {
        var release = new UpdateCheckResult(
            Version: "v1.2.1",
            DownloadUrl: "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.2.1/ZenithLauncher_Setup_v1.2.1.exe",
            ReleaseNotes: "<p><a href=\"https://example.com/setup.exe\"><img src=\"https://example.com/badge.svg\" alt=\"Download\"/></a></p>\n\n### What's New\n\n- Fixed crash on startup &amp; improved speed.",
            IsNewerThanCurrent: true);

        var vm = new UpdateNotificationViewModel(release);

        Assert.DoesNotContain("<p>", vm.ReleaseNotesShort, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", vm.ReleaseNotesShort, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<a", vm.ReleaseNotesShort, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("- Fixed crash on startup & improved speed.", vm.ReleaseNotesShort);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("<p><a href=\"https://example.com\"><img src=\"https://example.com/x.svg\"/></a></p>")]
    public void SanitizeReleaseNotes_ReturnsEmptyForBlankOrImageOnlyInput(string? input)
    {
        Assert.Equal("", UpdateNotificationViewModel.SanitizeReleaseNotes(input));
    }
}
