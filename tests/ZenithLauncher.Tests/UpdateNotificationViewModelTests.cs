using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class UpdateNotificationViewModelTests
{
    private sealed class StubUpdateService(bool succeed, UpdateFailureKind failureKind = UpdateFailureKind.None) : IUpdateService
    {
        public UpdateFailureKind LastFailureKind => failureKind;

        public Task<UpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken ct = default)
            => Task.FromResult(new UpdateCheckOutcome(UpdateCheckStatus.UpToDate));

        public Task<bool> DownloadAndApplyAsync(UpdateCheckResult update, CancellationToken ct = default, IProgress<DownloadProgress>? progress = null)
        {
            progress?.Report(new DownloadProgress(50, 20_000_000, 40_000_000));
            return Task.FromResult(succeed);
        }
    }

    [Fact]
    public void Constructor_PopulatesCompactVersionInfoAndReleasePageUrl()
    {
        var release = new UpdateCheckResult(
            Version: "v1.3.4",
            DownloadUrl: "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.4/ZenithLauncher_Setup_v1.3.4.exe",
            ReleaseNotes: "## Ignored changelog",
            IsNewerThanCurrent: true);

        var vm = new UpdateNotificationViewModel(release);

        Assert.False(string.IsNullOrWhiteSpace(vm.TitleText));
        Assert.StartsWith("v", vm.CurrentVersionText, StringComparison.Ordinal);
        Assert.Equal("v1.3.4", vm.NewVersionText);
        Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.3.4", vm.ReleasePageUrl);
        Assert.False(vm.HasError);
        Assert.False(vm.ShowProgress);
    }

    [Theory]
    [InlineData(UpdateFailureKind.ChecksumMismatch, "update_failed_checksum")]
    [InlineData(UpdateFailureKind.LaunchFailed, "update_failed_launch")]
    [InlineData(UpdateFailureKind.NetworkError, "update_failed")]
    public async Task UpdateCommand_ShowsSpecificErrorAndEnablesManualDownloadOnFailure(UpdateFailureKind failureKind, string expectedKey)
    {
        string? openedUrl = null;
        var release = new UpdateCheckResult(
            Version: "v1.3.4",
            DownloadUrl: "https://github.com/MrGiperTroll/Zenith-Launcher/releases/download/v1.3.4/ZenithLauncher_Setup_v1.3.4.exe",
            ReleaseNotes: "",
            IsNewerThanCurrent: true);

        var vm = new UpdateNotificationViewModel(release)
        {
            Updates = new StubUpdateService(succeed: false, failureKind: failureKind),
            OpenUrl = url => openedUrl = url
        };

        await vm.UpdateCommand.ExecuteAsync(null);

        Assert.False(vm.IsDownloading);
        Assert.False(vm.ShowProgress);
        Assert.True(vm.HasError);
        Assert.Equal(L10n.T(expectedKey), vm.ErrorText);

        vm.OpenReleasePageCommand.Execute(null);
        Assert.Equal("https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.3.4", openedUrl);
    }
}
