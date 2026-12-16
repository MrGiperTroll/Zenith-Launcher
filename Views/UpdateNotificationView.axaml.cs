using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Views;

public partial class UpdateNotificationView : UserControl
{
    public UpdateNotificationView()
    {
        InitializeComponent();
    }
}

public partial class UpdateNotificationViewModel : ObservableObject
{
    private readonly UpdateCheckResult _update;
    internal IUpdateService Updates { get; init; } = new GitHubUpdateService();
    internal Action<string> OpenUrl { get; init; } = OpenUrlInBrowser;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action? _closeWindow;

    [ObservableProperty] private string _titleText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string _updateButtonText = "";
    [ObservableProperty] private string _dismissText = "";
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private string _currentVersionText = "";
    [ObservableProperty] private string _newVersionText = "";
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private string _downloadLine = "";
    [ObservableProperty] private bool _showProgress;

    public string ReleasePageUrl { get; }

    public bool ShowIdleStatus => !ShowProgress && !HasError && !string.IsNullOrWhiteSpace(StatusText);

    partial void OnShowProgressChanged(bool value) => OnPropertyChanged(nameof(ShowIdleStatus));
    partial void OnHasErrorChanged(bool value) => OnPropertyChanged(nameof(ShowIdleStatus));
    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(ShowIdleStatus));

    public UpdateNotificationViewModel(UpdateCheckResult update, Action? closeWindow = null)
    {
        _update = update;
        _closeWindow = closeWindow;
        TitleText = L10n.T("update_title");
        UpdateButtonText = L10n.T("update_download");
        DismissText = L10n.T("update_later");
        var current = typeof(UpdateNotificationViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        CurrentVersionText = "v" + current.TrimStart('v', 'V');
        NewVersionText = "v" + update.Version.Trim().TrimStart('v', 'V');
        ReleasePageUrl = GitHubUpdateService.GetReleasePageUrl(update.Version);
    }

    private static void OpenUrlInBrowser(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void ReportProgress(DownloadProgress p)
    {
        DownloadPercent = Math.Clamp(p.Percent, 0, 100);
        var dlMb = p.DownloadedBytes / 1048576.0;
        DownloadLine = p.TotalBytes > 0
            ? $"{dlMb:F1} / {p.TotalBytes / 1048576.0:F1} MB • {DownloadPercent:0}%"
            : $"{dlMb:F1} MB • {DownloadPercent:0}%";
    }

    private void ShowFailure(UpdateFailureKind kind)
    {
        IsDownloading = false;
        ShowProgress = false;
        StatusText = "";
        UpdateButtonText = L10n.T("update_download");
        ErrorText = kind switch
        {
            UpdateFailureKind.ChecksumUnavailable or UpdateFailureKind.ChecksumMismatch => L10n.T("update_failed_checksum"),
            UpdateFailureKind.LaunchFailed => L10n.T("update_failed_launch"),
            _ => L10n.T("update_failed")
        };
        HasError = true;
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        try
        {
            OpenUrl(ReleasePageUrl);
            if (!HasError)
                StatusText = L10n.T("update_browser");
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Failed to open release page '{ReleasePageUrl}': {ex.Message}");
            ErrorText = L10n.T("update_failed");
            HasError = true;
        }
    }

    [RelayCommand]
    private async Task UpdateAsync()
    {
        if (IsDownloading) return;

        HasError = false;
        ErrorText = "";

        // Visual simulation for explicit --test-update / --mock-update runs only
        var cmdArgs = Environment.GetCommandLineArgs();
        bool isMockUpdateRun = cmdArgs.Any(a =>
            a.Equals("--test-update", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--mock-update", StringComparison.OrdinalIgnoreCase));
        if (isMockUpdateRun && _update.DownloadUrl.Contains("tag/v1.3.0", StringComparison.OrdinalIgnoreCase))
        {
            IsDownloading = true;
            ShowProgress = true;
            DownloadPercent = 0;
            StatusText = L10n.T("update_downloading");
            UpdateButtonText = "...";

            for (int i = 0; i <= 100; i += 5)
            {
                if (_cts.IsCancellationRequested) break;
                await Task.Delay(50);
                ReportProgress(new DownloadProgress(i, (long)(i * 450000), 45000000));
            }

            StatusText = L10n.T("update_installing");
            await Task.Delay(1200);
            IsDownloading = false;
            ShowProgress = false;
            StatusText = L10n.T("update_uptodate");
            UpdateButtonText = L10n.T("update_download");
            return;
        }

        // Non-installer asset (e.g. a web fallback URL): open it instead of downloading junk.
        if (!_update.DownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                StatusText = L10n.T("update_browser");
                OpenUrl(_update.DownloadUrl);
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Failed to open update fallback URL '{_update.DownloadUrl}': {ex.Message}");
                ShowFailure(UpdateFailureKind.NetworkError);
            }
            return;
        }

        IsDownloading = true;
        ShowProgress = true;
        DownloadPercent = 0;
        DownloadLine = "";
        StatusText = L10n.T("update_downloading");
        UpdateButtonText = "...";

        try
        {
            var service = Updates;
            var progress = new Progress<DownloadProgress>(ReportProgress);
            var success = await service.DownloadAndApplyAsync(_update, _cts.Token, progress);

            if (success)
            {
                StatusText = L10n.T("update_installing");

                await Task.Delay(350);
                (Avalonia.Application.Current as App)?.PrepareForRestart();
                Program.ReleaseSingleInstanceMutexForRestart();

                if (Avalonia.Application.Current?.ApplicationLifetime
                    is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime life)
                {
                    (life.MainWindow as MainWindow)?.ForceClose();
                    life.Shutdown();
                }
                else
                {
                    Environment.Exit(0);
                }
            }
            else
            {
                ShowFailure(service.LastFailureKind);
            }
        }
        catch (OperationCanceledException)
        {
            ShowFailure(UpdateFailureKind.NetworkError);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Unexpected error during update.", ex);
            ShowFailure(UpdateFailureKind.NetworkError);
        }
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (IsDownloading) return;
        _closeWindow?.Invoke();
    }
}
