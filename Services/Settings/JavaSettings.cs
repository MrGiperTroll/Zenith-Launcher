using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ZenithLauncher.Models;

namespace ZenithLauncher.Services.Settings;

internal static class JavaSettings
{
    public static bool Exists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public static bool IsInvalid(string path) =>
        !string.IsNullOrWhiteSpace(path) && path != "java" && !File.Exists(path);

    public static string RecommendedPath(params string[] slots) =>
        slots.FirstOrDefault(Exists) ?? JavaVersionHelper.FindJavaForVersion(21)
            ?? JavaVersionHelper.FindSystemJavaPath() ?? "";

    public static void RestoreSlots(LauncherConfigData config, Action<int, string> apply,
        Action<Action> post, Action<int, string> fillEmpty)
    {
        // Snapshot before probing: the config can be reused while discovery runs.
        (int Major, string Path)[] slots =
        [
            (25, config.Java25Path), (21, config.Java21Path), (17, config.Java17Path),
            (16, config.Java16Path), (11, config.Java11Path), (8, config.Java8Path)
        ];
        foreach (var (major, path) in slots)
            if (!string.IsNullOrWhiteSpace(path)) apply(major, path);

        var emptySlots = slots.Where(slot => string.IsNullOrWhiteSpace(slot.Path)).ToArray();
        if (emptySlots.Length == 0) return;

        _ = Task.Run(() =>
        {
            var found = emptySlots.Select(slot => (slot.Major, Path: Discover(slot.Major)))
                .Where(slot => slot.Path != null).ToArray();
            if (found.Length == 0) return;
            post(() =>
            {
                foreach (var (major, path) in found)
                    if (!string.IsNullOrWhiteSpace(path)) fillEmpty(major, path);
            });
        });
    }

    public static string? Discover(int major, string saved = "")
    {
        if (Exists(saved))
        {
            var detected = JavaVersionHelper.GetJavaMajor(saved);
            if (detected == major || detected == 0) return null;
        }
        return JavaVersionHelper.FindJavaForVersion(major);
    }

    public static async Task InstallAsync(int major, IProgress<double> progress,
        Func<int, IProgress<double>?, Task<bool>>? download)
    {
        if (download != null)
        {
            await download(major, progress);
        }
        else
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(JavaVersionHelper.AdoptiumDownloadUrl(major))
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex) { LauncherLog.Error("Failed to open the Java download page", ex); }
        }
    }
}
