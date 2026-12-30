using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Catalog;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Views;

public partial class UpdateNotificationView : UserControl
{
    public UpdateNotificationView()
    {
        InitializeComponent();
        Unloaded += (_, _) => (DataContext as UpdateNotificationViewModel)?.CancelDownload();
    }
}

public partial class UpdateNotificationViewModel : ObservableObject
{
    private readonly UpdateCheckResult _update;
    internal IUpdateService Updates { get; init; } = new GitHubUpdateService();
    internal Action<string> OpenUrl { get; init; } = OpenUrlInBrowser;
    private CancellationTokenSource? _downloadCts;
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
    partial void OnIsDownloadingChanged(bool value) => DismissText = value ? L10n.T("btn_cancel") : L10n.T("update_later");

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
        CatalogDownloadHelper.OpenUrlExternal(url, "Open update URL");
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
            UpdateFailureKind.PublisherNotVerified => L10n.T("update_failed_publisher"),
            UpdateFailureKind.UntrustedUrl => L10n.T("update_failed_untrusted"),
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
            using var mockCts = new CancellationTokenSource();
            _downloadCts = mockCts;
            IsDownloading = true;
            ShowProgress = true;
            DownloadPercent = 0;
            StatusText = L10n.T("update_downloading");
            UpdateButtonText = "...";

            try
            {
                for (int i = 0; i <= 100; i += 5)
                {
                    mockCts.Token.ThrowIfCancellationRequested();
                    await Task.Delay(50, mockCts.Token);
                    ReportProgress(new DownloadProgress(i, (long)(i * 450000), 45000000));
                }

                StatusText = L10n.T("update_installing");
                await Task.Delay(1200, mockCts.Token);
                IsDownloading = false;
                ShowProgress = false;
                StatusText = L10n.T("update_uptodate");
                UpdateButtonText = L10n.T("update_download");
            }
            catch (OperationCanceledException)
            {
                ResetAfterCancel();
            }
            finally
            {
                if (ReferenceEquals(_downloadCts, mockCts)) _downloadCts = null;
            }
            return;
        }

        // Portable and unregistered copies must not silently acquire an uninstaller or shortcuts.
        if (Updates.RequiresManualInstall)
        {
            OpenReleasePage();
            return;
        }

        // Non-installer asset (e.g. a web fallback URL): validate before opening in the browser.
        if (!_update.DownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var safeFallbackUrl = GitHubUpdateService.IsSafeReleasePageUrl(_update.DownloadUrl)
                ? _update.DownloadUrl
                : (GitHubUpdateService.IsSafeReleasePageUrl(ReleasePageUrl) ? ReleasePageUrl : null);
            if (safeFallbackUrl == null)
            {
                LauncherLog.Warn($"Rejected unsafe non-installer update URL '{_update.DownloadUrl}'.");
                ShowFailure(UpdateFailureKind.UntrustedUrl);
                return;
            }

            try
            {
                StatusText = L10n.T("update_browser");
                OpenUrl(safeFallbackUrl);
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Failed to open update fallback URL '{safeFallbackUrl}': {ex.Message}");
                ShowFailure(UpdateFailureKind.NetworkError);
            }
            return;
        }

        using var cts = new CancellationTokenSource();
        _downloadCts = cts;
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
            var success = await service.DownloadAndApplyAsync(_update, cts.Token, progress);

            if (success)
            {
                IsDownloading = false;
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
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ResetAfterCancel();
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
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
        }
    }

    private void ResetAfterCancel()
    {
        IsDownloading = false;
        ShowProgress = false;
        StatusText = "";
        DownloadLine = "";
        ErrorText = "";
        HasError = false;
        UpdateButtonText = L10n.T("update_download");
    }

    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (IsDownloading)
        {
            CancelDownload();
            return;
        }
        CancelDownload();
        _closeWindow?.Invoke();
    }
}
