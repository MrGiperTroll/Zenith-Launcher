using System;
using System.Linq;
using System.Threading.Tasks;

namespace ZenithLauncher.Services.Shell;

internal static class ShellUpdates
{
    private static bool MockRequested()
    {
        var args = Environment.GetCommandLineArgs();
        return args.Any(a => a.Equals("--test-update", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--mock-update", StringComparison.OrdinalIgnoreCase));
    }

    // Manual preview opens the mock without clearing the checking status.
    public static async Task<UpdateCheckOutcome?> CheckNowAsync(IUpdateService updates)
    {
        if (!MockRequested()) return await updates.CheckForUpdatesAsync();
        await Task.Delay(200);
        return null;
    }

    public static async Task CheckInBackgroundAsync(IUpdateService updates, Action<UpdateCheckResult> available)
    {
        try
        {
            if (MockRequested())
            {
                await Task.Delay(400);
                available(MockRelease());
                return;
            }

            await Task.Delay(5000);
            var result = await updates.CheckForUpdatesAsync();
            if (result is { Status: UpdateCheckStatus.Available, Release: { } release })
                available(release);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LauncherLog.Error("Background update check failed.", ex);
        }
    }

    public static UpdateCheckResult MockRelease()
    {
        return new UpdateCheckResult(
            Version: "1.3.0",
            DownloadUrl: "https://github.com/MrGiperTroll/Zenith-Launcher/releases/tag/v1.3.0",
            ReleaseNotes: "## ru\n• Переработан интерфейс лаунчера и дизайн окон\n• Улучшена производительность загрузки профилей\n• Добавлена поддержка новых версий Fabric и Forge\n• Оптимизировано потребление оперативной памяти\n\n## en\n• Redesigned launcher interface and window styles\n• Improved profile loading performance\n• Added support for newer Fabric and Forge builds\n• Optimized memory consumption\n\n## uk\n• Оновлено інтерфейс лаунчера та оформлення вікон\n• Покращено швидкодію завантаження профілів\n• Додано підтримку нових версій Fabric та Forge\n• Оптимізовано споживання оперативної пам'яті",
            IsNewerThanCurrent: true);
    }

}
