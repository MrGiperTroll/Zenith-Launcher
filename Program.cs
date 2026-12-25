using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ZenithLauncher.Services;

namespace ZenithLauncher;

class Program
{
    public const string SingleInstancePipeName = "ZenithLauncher_SingleInstance_IPC";
    private const string SingleInstanceMutexName = @"Local\ZenithLauncher_SingleInstance_Mutex";
    private static Mutex? _singleInstanceMutex;
    public static bool StartupHardwareAcceleration { get; private set; } = true;

    public static void ReleaseSingleInstanceMutexForRestart()
    {
        var mutex = _singleInstanceMutex;
        _singleInstanceMutex = null;
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); } catch { }
        try { mutex.Dispose(); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", SetLastError = true)]
    private static extern void SetCurrentProcessExplicitAppUserModelID([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string AppID);

    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                SetCurrentProcessExplicitAppUserModelID("Zenith.Launcher");
            }
            catch
            {
            }
        }

        // Headless Discord RPC validation: connects to the real desktop client,
        // performs the handshake, sends a presence and requires the echo
        // acknowledgement. Exit code 0 = PASS, 3 = FAIL.
        if (args != null && args.Any(a => a.Equals("--rpc-selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var ok = Task.Run(() => DiscordPresenceService.RunSelfTestAsync()).GetAwaiter().GetResult();
            Console.WriteLine(ok ? "RPC-SELFTEST RESULT: PASS" : "RPC-SELFTEST RESULT: FAIL");
            return ok ? 0 : 3;
        }

        if (args != null && args.Length >= 2 &&
            args[0].Equals("--restart", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(args[1], out var oldPid))
        {
            try
            {
                using var oldProc = System.Diagnostics.Process.GetProcessById(oldPid);
                if (!oldProc.HasExited)
                    oldProc.WaitForExit(4000);
            }
            catch { }
        }

        {
            bool createdNew = false;
            Mutex? candidate = null;
            bool isRestart = args != null && args.Any(a => a.Equals("--restart", StringComparison.OrdinalIgnoreCase));
            int attempts = isRestart ? 25 : 1;

            for (int attempt = 0; attempt < attempts; attempt++)
            {
                candidate = new Mutex(true, SingleInstanceMutexName, out createdNew);
                if (createdNew) break;
                candidate.Dispose();
                candidate = null;
                if (attempt + 1 < attempts) Thread.Sleep(80);
            }

            if (!createdNew)
            {
                return NotifyExistingInstance(args ?? []) ? 0 : 1;
            }
            _singleInstanceMutex = candidate;
        }

        var logFile = string.Empty;
        try
        {
            Directory.CreateDirectory(ZenithPaths.AppDataDir);
            logFile = ZenithPaths.CrashLogPath;
            File.WriteAllText(logFile, $"[{DateTime.Now}] Starting Zenith Launcher...\n");
        }
        catch
        {
            // crash log is best-effort — never let it block startup
        }

        try
        {
            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                AppendLog(logFile, $"[CRITICAL UNHANDLED] {e.ExceptionObject}\n");
                LauncherLog.Flush();
            };

            var exitCode = BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args ?? Array.Empty<string>());

            if (exitCode != 0) return exitCode;
            AppendLog(logFile, $"[{DateTime.Now}] Application lifetime completed cleanly.\n");
        }
        catch (Exception ex)
        {
            AppendLog(logFile, $"[STARTUP EXCEPTION] {ex}\n");
            return 1;
        }
        finally
        {
            // Guaranteed resource release: watchdog and event-pump threads are
            // signalled to stop and the IPC pipe is disposed even if the UI
            // lifetime ended through an unexpected path.
            try { LauncherLog.Flush(); } catch { }
            try { DiscordPresenceService.Shutdown(); } catch { }
            ReleaseSingleInstanceMutexForRestart();
        }

        return 0;
    }

    internal static bool NotifyExistingInstance(string[] args, string pipeName = SingleInstancePipeName)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            var launch = args.Length >= 2 && args[0].Equals("--launch", StringComparison.OrdinalIgnoreCase);
            var command = "SHOW";
            if (launch)
            {
                command = "LAUNCH " + Convert.ToBase64String(Encoding.UTF8.GetBytes(args[1]));
                if (args.Length >= 4 && args[2].Equals("--quickPlaySingleplayer", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[3]))
                    command += " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(args[3]));
            }
            client.Write(Encoding.UTF8.GetBytes(command + "\n"));
            return true;
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Cannot forward launcher command: {ex.Message}");
            return false;
        }
    }

    internal static async Task<string[]?> ReadCommandAsync(Stream input, CancellationToken token)
    {
        using var reader = new StreamReader(input, Encoding.UTF8, false, 1024, leaveOpen: true);
        var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
        if (line == "SHOW") return [];
        if (line == null || !line.StartsWith("LAUNCH ", StringComparison.Ordinal)) return null;
        try
        {
            var parts = line[7..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            var target = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
            if (string.IsNullOrWhiteSpace(target)) return null;
            if (parts.Length >= 2)
            {
                var world = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                if (!string.IsNullOrWhiteSpace(world))
                    return ["--launch", target, "--quickPlaySingleplayer", world];
            }
            return ["--launch", target];
        }
        catch (FormatException) { return null; }
    }

    private static void AppendLog(string logFile, string text)
    {
        if (string.IsNullOrEmpty(logFile)) return;
        try { File.AppendAllText(logFile, text); }
        catch { }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();
#if DEBUG
        builder = builder.LogToTrace();
#endif

        try
        {
            var cfg = Models.LauncherConfigData.Load();
            if (!string.IsNullOrWhiteSpace(cfg.CustomInstancesDir) && Path.IsPathRooted(cfg.CustomInstancesDir))
                ZenithPaths.CustomInstancesDirOverride = cfg.CustomInstancesDir.Trim();
            StartupHardwareAcceleration = cfg.HardwareAcceleration;
            if (!cfg.HardwareAcceleration && OperatingSystem.IsWindows())
            {
                builder = builder.With(new Win32PlatformOptions
                {
                    RenderingMode = new[] { Win32RenderingMode.Software },
                    CompositionMode = new[] { Win32CompositionMode.RedirectionSurface }
                });
            }
            builder = builder.With(new SkiaOptions
            {
                MaxGpuResourceSizeBytes = cfg.HardwareAcceleration ? 8L * 1024 * 1024 : 4L * 1024 * 1024
            });
        }
        catch { }

        return builder;
    }
}
