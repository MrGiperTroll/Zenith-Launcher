using System;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using ZenithLauncher.Services;

namespace ZenithLauncher;

public partial class App : Application
{
    private CancellationTokenSource? _singleInstancePipeCts;
    private Task<MainWindowViewModel.StartupServices>? _startup;
    public override void Initialize()
    {
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            try
            {
                AppendCrashLog($"\n[{DateTime.Now}] UNHANDLED CRASH: {e.ExceptionObject}\n");
                LauncherLog.Error("Unhandled crash", e.ExceptionObject as Exception ?? new Exception($"{e.ExceptionObject}"));
                LauncherLog.Flush();
            }
            catch { }
        };
        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            try
            {
                AppendCrashLog($"\n[{DateTime.Now}] UNOBSERVED TASK: {e.Exception}\n");
                LauncherLog.Error("Unobserved task exception", e.Exception);
                LauncherLog.Flush();
            }
            catch { }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
            _startup = Task.Run(MainWindowViewModel.StartupServices.Prepare);
        AvaloniaXamlLoader.Load(this);
        ZenithLauncher.UI.Animations.ZenithMotion.ApplyHoverTransitionResources(
            ZenithLauncher.UI.Animations.ZenithMotion.IsEnabled, this);
        Name = "Zenith Launcher";
    }

    public override void OnFrameworkInitializationCompleted()
    {
        try
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _startup is { } startup)
            {
                _startup = null;
                Dispatcher.UIThread.Post(() => OpenDesktop(desktop, startup));
            }
            base.OnFrameworkInitializationCompleted();
        }
        catch (Exception ex)
        {
            try
            {
                AppendCrashLog($"[FRAMEWORK INIT EXCEPTION] {ex}\n");
                LauncherLog.Flush();
            }
            catch { }
            throw;
        }
    }

    private async void OpenDesktop(IClassicDesktopStyleApplicationLifetime desktop, Task<MainWindowViewModel.StartupServices> startup)
    {
        try
        {
            var vm = new MainWindowViewModel(launchService: null, initializeDiscordRpc: true, startup: await startup);
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            SetupTrayIcon(desktop);
            StartSingleInstanceListener(desktop);

            try
            {
                var skiaCpuLimit = Program.StartupHardwareAcceleration ? 16 * 1024 * 1024 : 8 * 1024 * 1024;
                SkiaSharp.SKGraphics.SetResourceCacheTotalByteLimit(skiaCpuLimit);
                SkiaSharp.SKGraphics.SetResourceCacheSingleAllocationByteLimit(4 * 1024 * 1024);
            }
            catch { }

            desktop.Exit += (_, _) =>
            {
                try { _singleInstancePipeCts?.Cancel(); } catch { }
                _singleInstancePipeCts?.Dispose();
                _singleInstancePipeCts = null;
            };

            desktop.MainWindow.Show();
            if (args.Length >= 2 && args[0].Equals("--launch", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.UIThread.Post(async () =>
                {
                    try { await vm.CheckCommandLineLaunchAsync(args); }
                    catch (Exception ex) { LauncherLog.Error("Startup launch failed", ex); }
                });
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Desktop startup failed", ex);
            ReportFatalStartupCrash(ex);
            desktop.Shutdown(1);
        }
    }

    internal static string FormatStartupCrashMessage(Exception ex, string crashLogPath)
    {
        var summary = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return $"Zenith Launcher failed to start:\n\n{summary}\n\nCrash log saved to:\n{crashLogPath}";
    }

    private static void AppendCrashLog(string entry)
    {
        var crashPath = ZenithPaths.CrashLogPath;
        var crashDir = System.IO.Path.GetDirectoryName(crashPath);
        if (!string.IsNullOrEmpty(crashDir))
            System.IO.Directory.CreateDirectory(crashDir);
        System.IO.File.AppendAllText(crashPath, entry);
    }

    private static void ReportFatalStartupCrash(Exception ex)
    {
        var crashLogPath = ZenithPaths.CrashLogPath;
        try
        {
            AppendCrashLog($"[{DateTime.Now}] [DESKTOP STARTUP CRASH] {ex}\n");
        }
        catch { }

        try { LauncherLog.Flush(); } catch { }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                _ = MessageBoxW(IntPtr.Zero, FormatStartupCrashMessage(ex, crashLogPath), "Zenith Launcher", MbOk | MbIconError);
            }
            catch { }
        }
    }

    private const uint MbOk = 0x00000000;
    private const uint MbIconError = 0x00000010;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var icons = TrayIcon.GetIcons(this);
            if (icons == null)
            {
                icons = new TrayIcons();
                TrayIcon.SetIcons(this, icons);
            }

            var trayIcon = new TrayIcon
            {
                ToolTipText = "Zenith Launcher",
                IsVisible = true,
            };

            try
            {
                trayIcon.Icon = desktop.MainWindow?.Icon;
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Failed to load tray icon: {ex.Message}");
            }

            trayIcon.Clicked += (_, _) =>
            {
                if (desktop.MainWindow is MainWindow mainWin)
                {
                    mainWin.ShowAndActivate();
                }
            };

            var menu = new NativeMenu();
            var openItem = new NativeMenuItem(L10n.T("tray_open"));
            openItem.Click += (_, _) =>
            {
                if (desktop.MainWindow is MainWindow mainWin)
                {
                    mainWin.ShowAndActivate();
                }
            };

            var exitItem = new NativeMenuItem(L10n.T("tray_exit"));
            exitItem.Click += (_, _) =>
            {
                if (desktop.MainWindow is MainWindow mainWin)
                {
                    mainWin.ForceClose();
                }
                else
                {
                    desktop.Shutdown();
                }
            };

            void UpdateTrayLanguage()
            {
                openItem.Header = L10n.T("tray_open");
                exitItem.Header = L10n.T("tray_exit");
            }
            L10n.LanguageChanged += UpdateTrayLanguage;
            desktop.Exit += (_, _) => L10n.LanguageChanged -= UpdateTrayLanguage;

            menu.Items.Add(openItem);
            menu.Items.Add(exitItem);

            trayIcon.Menu = menu;
            icons.Add(trayIcon);
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Tray icon initialization skipped or failed: {ex.Message}");
        }
    }

    public void PrepareForRestart()
    {
        try { _singleInstancePipeCts?.Cancel(); } catch { }
        try { _singleInstancePipeCts?.Dispose(); } catch { }
        _singleInstancePipeCts = null;

        try
        {
            var icons = TrayIcon.GetIcons(this);
            if (icons != null)
            {
                foreach (var icon in icons)
                {
                    icon.IsVisible = false;
                    icon.Dispose();
                }
                icons.Clear();
            }
        }
        catch { }
    }

    private void StartSingleInstanceListener(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _singleInstancePipeCts?.Cancel();
        _singleInstancePipeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _singleInstancePipeCts = cts;

        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        Program.SingleInstancePipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var args = await Program.ReadCommandAsync(server, timeout.Token).ConfigureAwait(false);
                    if (args == null) continue;
                    Dispatcher.UIThread.Post(async () =>
                    {
                        if (desktop.MainWindow is not MainWindow mainWin) return;
                        mainWin.ShowAndActivate();
                        if (args.Length == 0 || mainWin.DataContext is not MainWindowViewModel vm) return;
                        try { await vm.CheckCommandLineLaunchAsync(args); }
                        catch (Exception ex) { LauncherLog.Error("Shortcut launch failed", ex); }
                    });
                }
                catch (OperationCanceledException) when (!cts.IsCancellationRequested) { continue; }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LauncherLog.Warn($"Single-instance listener error: {ex.Message}");
                    try { await Task.Delay(500, cts.Token).ConfigureAwait(false); }
                    catch { break; }
                }
            }
        }, cts.Token);
    }
}
