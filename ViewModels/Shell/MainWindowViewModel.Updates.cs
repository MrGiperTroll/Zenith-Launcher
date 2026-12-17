using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Shell;
using ZenithLauncher.Views;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty] private UpdateNotificationViewModel? _updateVm;
    [ObservableProperty] private bool _isUpdateOpen;
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private bool _isUpdateChecking;

    [RelayCommand]
    private void CloseUpdate()
    {
        IsUpdateOpen = false;
    }

    [RelayCommand]
    private void OpenAvailableUpdate()
    {
        if (UpdateVm != null)
        {
            IsUpdateOpen = true;
            return;
        }

        _ = CheckForUpdatesNowAsync();
    }

    [RelayCommand]
    private async Task CheckForUpdatesNowAsync()
    {
        if (IsUpdateChecking) return;
        IsUpdateChecking = true;
        StatusText = L10n.T("update_checking");
        try
        {
            var result = await ShellUpdates.CheckNowAsync(_updates);
            if (result == null)
            {
                OpenMockUpdate();
                return;
            }

            if (result is { Status: UpdateCheckStatus.Available, Release: { } release })
            {
                StatusText = "";
                OpenUpdate(release);
                return;
            }
            StatusText = L10n.T(result.Status == UpdateCheckStatus.UpToDate ? "update_uptodate" : "update_check_failed");
            ShowInfoDialog(L10n.T("update_btn"), StatusText);
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Manual update check failed.", ex);
            StatusText = L10n.T("update_check_failed");
            ShowInfoDialog(L10n.T("update_btn"), StatusText);
        }
        finally
        {
            IsUpdateChecking = false;
        }
    }

    public void OpenMockUpdate() => OpenUpdate(ShellUpdates.MockRelease());

    private void OpenUpdate(UpdateCheckResult result)
    {
        UpdateVm = new UpdateNotificationViewModel(result, () =>
        {
            IsUpdateOpen = false;
        }) { Updates = _updates };
        IsUpdateAvailable = true;
        IsUpdateOpen = true;
    }
}
