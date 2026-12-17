using System;
using System.IO;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Xunit;
using ZenithLauncher;
using ZenithLauncher.Models;
using ZenithLauncher.Services;

[assembly: AvaloniaTestApplication(typeof(ZenithLauncher.Tests.TestAppBuilder))]
// A late background post can claim Dispatcher.UIThread between per-test resets.
// Start on the Headless thread even when xUnit schedules a plain Fact first.
[assembly: AvaloniaTestFramework]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ZenithLauncher.Tests;

public class TestAppBuilder
{
    private static readonly string BootTempDir = Path.Combine(
        Path.GetTempPath(),
        "ZenithLauncher_TestBoot_" + Guid.NewGuid().ToString("N"));

    public static AppBuilder BuildAvaloniaApp()
    {
        Directory.CreateDirectory(BootTempDir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Directory.Exists(BootTempDir))
                    Directory.Delete(BootTempDir, recursive: true);
            }
            catch
            {
                // Ignore transient file locks on shutdown
            }
        };

        ZenithPaths.AppDataDirOverride = BootTempDir;
        ZenithLauncher.Services.Plugins.AiCrashDoctorService.DisableDefaultNetworkForTests = true;
        LauncherConfigData.ResetCacheForTests();

        return AppBuilder.Configure<App>()
            // Exercise real PNG decoding, not the headless platform's square placeholder.
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
