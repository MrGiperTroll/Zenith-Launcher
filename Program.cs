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
        var mutex = Interlocked.Exchange(ref _singleInstanceMutex, null);
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); } catch (Exception ex) { TraceFallback("release instance mutex", ex); }
        try { mutex.Dispose(); } catch (Exception ex) { TraceFallback("dispose instance mutex", ex); }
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
            catch (Exception ex) { TraceFallback("set Windows app identity", ex); }
        }

        if (args != null && args.Any(a => a.Equals("--rpc-selftest", StringComparison.OrdinalIgnoreCase)))
            return RunHeadlessRpcSelfTest();

        if (args != null && args.Length >= 2 &&
            args[0].Equals("--restart", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(args[1], out var oldPid) &&
            oldPid > 0 &&
            oldPid != Environment.ProcessId)
        {
            try
            {
                using var currentProc = System.Diagnostics.Process.GetCurrentProcess();
                using var oldProc = System.Diagnostics.Process.GetProcessById(oldPid);
                var expectedName = currentProc.ProcessName;
                if (string.Equals(oldProc.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(oldProc.ProcessName, "Zenith Launcher", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(oldProc.ProcessName, "ZenithLauncher", StringComparison.OrdinalIgnoreCase))
                {
                    if (!oldProc.HasExited)
                        oldProc.WaitForExit(4000);
                }
            }
            catch (ArgumentException) { /* Previous process already exited. */ }
            catch (Exception ex) { TraceFallback("wait for previous instance", ex); }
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
            try { LauncherLog.Flush(); } catch (Exception ex) { TraceFallback("flush logger", ex); }
            try { DiscordPresenceService.Shutdown(); } catch (Exception ex) { TraceFallback("stop Discord presence", ex); }
            ReleaseSingleInstanceMutexForRestart();
        }

        return 0;
    }

    // CLI only; completes before acquiring the desktop mutex or creating the UI.
    // Keep Main synchronous so normal Avalonia startup stays on the original STA.
    private static int RunHeadlessRpcSelfTest()
    {
        var ok = Task.Run(() => DiscordPresenceService.RunSelfTestAsync()).GetAwaiter().GetResult();
        Console.WriteLine(ok ? "RPC-SELFTEST RESULT: PASS" : "RPC-SELFTEST RESULT: FAIL");
        return ok ? 0 : 3;
    }

    private static void TraceFallback(string operation, Exception error) =>
        System.Diagnostics.Trace.TraceWarning($"Startup: {operation}: {error.GetType().Name}");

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

    internal const int MaxIpcLineBytes = 8192;

    internal static async Task<string[]?> ReadCommandAsync(Stream input, CancellationToken token)
    {
        var buffer = new byte[MaxIpcLineBytes];
        var oneByte = new byte[1];
        int length = 0;
        bool sawNewline = false;

        while (true)
        {
            var read = await input.ReadAsync(oneByte.AsMemory(0, 1), token).ConfigureAwait(false);
            if (read == 0)
                break;

            var b = oneByte[0];
            if (b == (byte)'\n')
            {
                sawNewline = true;
                break;
            }

            if (length >= MaxIpcLineBytes)
                return null;

            buffer[length++] = b;
        }

        if (length == 0 && !sawNewline)
            return null;
        if (length > 0 && buffer[length - 1] == (byte)'\r')
            length--;

        var line = Encoding.UTF8.GetString(buffer, 0, length);
        if (line == "SHOW") return [];
        if (!line.StartsWith("LAUNCH ", StringComparison.Ordinal)) return null;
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
        catch (Exception ex) { TraceFallback("append crash log", ex); }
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
        catch (Exception ex) { TraceFallback("configure rendering from preferences", ex); }

        return builder;
    }
}
