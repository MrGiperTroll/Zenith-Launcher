using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;
using ZenithLauncher.Views;

namespace ZenithLauncher.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty] private UpdateNotificationViewModel? _updateVm;
    [ObservableProperty] private bool _isUpdateOpen;
    [ObservableProperty] private bool _isUpdateAvailable;
    [ObservableProperty] private bool _isUpdateChecking;

    private async Task CheckForUpdatesBackgroundAsync()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Any(a => a.Equals("--test-update", StringComparison.OrdinalIgnoreCase) || a.Equals("--mock-update", StringComparison.OrdinalIgnoreCase)))
            {
                await Task.Delay(400);
                Dispatcher.UIThread.Post(OpenMockUpdate);
                return;
            }

            await Task.Delay(5000);
            var service = new GitHubUpdateService();
            var result = await service.CheckForUpdatesAsync();
            if (result is { Status: UpdateCheckStatus.Available, Release: { } release })
                Dispatcher.UIThread.Post(() => OpenUpdate(release));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LauncherLog.Error("Background update check failed.", ex);
        }
    }

    [RelayCommand]
    private void CloseUpdate()
    {
        IsUpdateOpen = false;
        IsUpdateAvailable = false;
    }

    [RelayCommand]
    private async Task CheckForUpdatesNowAsync()
    {
        if (IsUpdateChecking) return;
        IsUpdateChecking = true;
        StatusText = L10n.T("update_checking");
        try
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Any(a => a.Equals("--test-update", StringComparison.OrdinalIgnoreCase) || a.Equals("--mock-update", StringComparison.OrdinalIgnoreCase)))
            {
                await Task.Delay(200);
                OpenMockUpdate();
                return;
            }

            var result = await new GitHubUpdateService().CheckForUpdatesAsync();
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

    public void OpenMockUpdate()
    {
        var result = new UpdateCheckResult(
            Version: "1.2.0",
            DownloadUrl: "https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.2.0",
            ReleaseNotes: "## ru\n• Переработан интерфейс лаунчера и дизайн окон\n• Улучшена производительность загрузки профилей\n• Добавлена поддержка новых версий Fabric и Forge\n• Оптимизировано потребление оперативной памяти\n\n## en\n• Redesigned launcher interface and window styles\n• Improved profile loading performance\n• Added support for newer Fabric and Forge builds\n• Optimized memory consumption\n\n## uk\n• Оновлено інтерфейс лаунчера та оформлення вікон\n• Покращено швидкодію завантаження профілів\n• Додано підтримку нових версій Fabric та Forge\n• Оптимізовано споживання оперативної пам'яті",
            IsNewerThanCurrent: true);

        OpenUpdate(result);
    }

    private void OpenUpdate(UpdateCheckResult result)
    {
        UpdateVm = new UpdateNotificationViewModel(result, () =>
        {
            IsUpdateOpen = false;
            IsUpdateAvailable = false;
        });
        IsUpdateAvailable = true;
        IsUpdateOpen = true;
    }
}
