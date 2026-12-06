using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZenithLauncher.Services;

namespace ZenithLauncher.ViewModels;

/// <summary>
/// Server runtime process management, isolated per-server console buffers,
/// Java/JVM/RAM launch settings, and network endpoints.
/// </summary>
public partial class CreateServerViewModel
{
    private Process? _serverProcess;
    private StreamWriter? _serverStdin;
    private bool _restartRequested;
    private CancellationTokenSource? _stopTimeoutCts;

    // Console state (Tab 6). Each server owns an isolated buffer, see _consoleBuffers.
    [ObservableProperty] private string _consoleLogText = "";
    [ObservableProperty] private string _consoleCommandText = "";

    /// <summary>Per-server console buffers keyed by server name (case-insensitive).</summary>
    private readonly Dictionary<string, string> _consoleBuffers = new(StringComparer.OrdinalIgnoreCase);
    private string? _consoleOwner;
    private string? _runningServerName;

    /// <summary>Raised after the visible console text changes so the view can auto-scroll.</summary>
    public event Action? ConsoleUpdated;

    // Technical Settings (Tab 3: Settings)
    [ObservableProperty] private string _serverJavaPath = "";
    [ObservableProperty] private string _serverJvmArgs = "";
    [ObservableProperty] private int _serverRamMb = 4096;
    [ObservableProperty] private string _serverSettingsStatusMessage = "";

    // Overview Live Status & Inline Edit Properties
    [ObservableProperty] private bool _isServerRunning;
    [ObservableProperty] private bool _isServerStopping;
    [ObservableProperty] private bool _isForceStopAvailable;
    [ObservableProperty] private bool _hasJavaMissingWarning;
    [ObservableProperty] private int _missingJavaMajor = 25;
    [ObservableProperty] private string _javaMissingWarningText = "";

    public string StopButtonText => IsServerStopping ? L10n.T("cs_server_stopping") : L10n.T("cs_stop_server");
    public string DownloadJavaButtonText => string.Format(L10n.T("cs_download_java"), MissingJavaMajor);
    public bool CanShowStopButton => IsServerRunning;

    partial void OnIsServerStoppingChanged(bool value) => OnPropertyChanged(nameof(StopButtonText));

    [ObservableProperty] private string _serverSoftwareDisplay = "Vanilla";
    [ObservableProperty] private string _serverAllocatedRamDisplay = "4096 MB";
    [ObservableProperty] private string _uptimeText = "00:00:00";
    [ObservableProperty] private string _serverIpDisplay = "localhost:25565";
    [ObservableProperty] private bool _isIpCopied;
    public bool CanEditServer => !IsServerRunning;

    partial void OnIsServerRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditServer));
        OnPropertyChanged(nameof(CanShowStopButton));
    }

    public ObservableCollection<ServerNetworkEndpoint> NetworkEndpoints { get; } = new();

    /// <summary>Flushes the visible console into its owner's buffer.</summary>
    private void FlushConsoleBuffer()
    {
        if (!string.IsNullOrWhiteSpace(_consoleOwner))
            _consoleBuffers[_consoleOwner] = ConsoleLogText ?? "";
    }

    /// <summary>
    /// Keeps the launch-arguments flags in sync when the RAM slider moves,
    /// so the -Xmx value in the textbox never goes stale.
    /// </summary>
    partial void OnServerRamMbChanged(int value)
    {
        try
        {
            var synced = ServerPropertiesRules.WithRamFlags(ServerJvmArgs, value);
            if (synced != ServerJvmArgs)
                ServerJvmArgs = synced;
        }
        catch { }
    }

    [RelayCommand]
    public async Task CopyIpAsync() => await CopyAddressAsync(ServerIpDisplay);

    [RelayCommand]
    public async Task SelectAndCopyAddressAsync(string? address)
    {
        if (!string.IsNullOrWhiteSpace(address))
        {
            ServerIpDisplay = address;
        }
        await CopyAddressAsync(address);
    }

    [RelayCommand]
    public async Task CopyAddressAsync(string? address)
    {
        var target = string.IsNullOrWhiteSpace(address) ? ServerIpDisplay : address;
        try
        {
            var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null;
            if (topLevel?.Clipboard != null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(target));
                await topLevel.Clipboard.SetDataAsync(transfer);
            }
            IsIpCopied = true;
            _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.UIThread.Post(() => IsIpCopied = false));
        }
        catch { }
    }

    public async Task RefreshNetworkEndpointsAsync()
    {
        var port = int.TryParse(PropsPort, out var p) ? p : 25565;
        List<ServerNetworkEndpoint> list;
        try
        {
            list = await Task.Run(() => ServerCreatorService.GetLocalNetworkEndpoints(port));
        }
        catch { return; }
        NetworkEndpoints.Clear();
        foreach (var ep in list)
        {
            NetworkEndpoints.Add(ep);
        }
        ServerIpDisplay = $"localhost:{port}";
    }

    public void RefreshNetworkEndpoints() => _ = RefreshNetworkEndpointsAsync();

    [RelayCommand]
    public async Task StopServerAsync()
    {
        if (!IsServerRunning || _serverProcess == null || _serverProcess.HasExited)
        {
            IsServerRunning = false;
            IsServerStopping = false;
            IsForceStopAvailable = false;
            return;
        }

        IsServerStopping = true;
        IsForceStopAvailable = false;

        try
        {
            if (_serverStdin != null)
            {
                await _serverStdin.WriteLineAsync("stop");
                await _serverStdin.FlushAsync();

                // Non-blocking trailing newline after short delay to unblock any pause or confirmation
                _ = Task.Delay(1500).ContinueWith(async _ =>
                {
                    try
                    {
                        if (_serverStdin != null && IsServerRunning)
                        {
                            await _serverStdin.WriteLineAsync();
                            await _serverStdin.FlushAsync();
                        }
                    }
                    catch { }
                });
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Warn($"Could not send 'stop' to server stdin: {ex.Message}");
        }

        _stopTimeoutCts?.Cancel();
        try { _stopTimeoutCts?.Dispose(); } catch { }
        _stopTimeoutCts = new CancellationTokenSource();
        var ct = _stopTimeoutCts.Token;

        _ = Task.Delay(10000, ct).ContinueWith(t =>
        {
            if (!t.IsCanceled)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsServerRunning && IsServerStopping)
                    {
                        IsForceStopAvailable = true;
                    }
                });
            }
        }, ct);
    }

    [RelayCommand]
    public void RestartServer()
    {
        if (!IsServerRunning || _serverProcess == null || _serverProcess.HasExited)
        {
            RunServer();
            return;
        }
        _restartRequested = true;
        _ = StopServerAsync();
    }

    [RelayCommand]
    public void ForceStopServer()
    {
        try
        {
            if (_serverProcess != null && !_serverProcess.HasExited)
            {
                _serverProcess.Kill(true);
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to force stop server", ex);
        }
        finally
        {
            IsServerRunning = false;
            IsServerStopping = false;
            IsForceStopAvailable = false;
            _runningServerName = null;
            _restartRequested = false;
            try { _stopTimeoutCts?.Cancel(); _stopTimeoutCts?.Dispose(); } catch { }
            _stopTimeoutCts = null;
            _uptimeTimer.Stop();
            UptimeText = "00:00:00";
            try { _serverStdin?.Dispose(); } catch { }
            try { _serverProcess?.Dispose(); } catch { }
            _serverProcess = null;
            _serverStdin = null;
        }
    }

    [RelayCommand]
    public void OpenLogs()
    {
        SelectedTab = 6;
        if (string.IsNullOrEmpty(ConsoleLogText))
            _ = LoadLatestLogAsync();
        else
            ConsoleUpdated?.Invoke();
    }

    [RelayCommand]
    public void RunServer()
    {
        var dir = IsDashboardMode && !string.IsNullOrWhiteSpace(ActiveServerDirectory)
            ? ActiveServerDirectory
            : CreatedServerDirectory;

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        try
        {
            // Resolve Java for THIS server's game version, not the wizard selection.
            var versionForJava = !string.IsNullOrWhiteSpace(ServerMinecraftVersion)
                ? ServerMinecraftVersion
                : SelectedVersion;
            var javaPath = JavaVersionHelper.FindOrResolveServerJava(dir, versionForJava, out int reqMajor);
            if (string.IsNullOrWhiteSpace(javaPath))
            {
                MissingJavaMajor = reqMajor;
                JavaMissingWarningText = string.Format(L10n.T("cs_java_missing_warn"), reqMajor);
                HasJavaMissingWarning = true;
                OnPropertyChanged(nameof(DownloadJavaButtonText));
                return;
            }

            HasJavaMissingWarning = false;
            ServerCreatorService.EnsureRunBatJava(dir, javaPath);

            var batPath = Path.Combine(dir, "run.bat");
            if (File.Exists(batPath))
            {
                var title = SelectedServerName ?? Path.GetFileName(dir);
                var p = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c title Minecraft Server - {title} & run.bat",
                        WorkingDirectory = dir,
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    },
                    EnableRaisingEvents = true
                };

                p.Exited += (s, e) =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        IsServerRunning = false;
                        IsServerStopping = false;
                        IsForceStopAvailable = false;
                        _runningServerName = null;
                        var restart = _restartRequested;
                        _restartRequested = false;
                        try { _stopTimeoutCts?.Cancel(); _stopTimeoutCts?.Dispose(); } catch { }
                        _stopTimeoutCts = null;
                        _uptimeTimer.Stop();
                        UptimeText = "00:00:00";
                        try { _serverStdin?.Dispose(); } catch { }
                        var proc = _serverProcess;
                        _serverProcess = null;
                        _serverStdin = null;
                        try { proc?.Dispose(); } catch { }
                        if (restart)
                            RunServer();
                    });
                };

                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null) AppendConsoleLog(e.Data);
                };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null) AppendConsoleLog(e.Data);
                };

                if (p.Start())
                {
                    _serverProcess = p;
                    _serverStdin = p.StandardInput;
                    _serverStdin.AutoFlush = true;
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    _serverStartTime = DateTime.Now;
                    _runningServerName = SelectedServerName;
                    FlushConsoleBuffer();
                    if (!string.IsNullOrWhiteSpace(_runningServerName))
                        _consoleBuffers[_runningServerName] = ConsoleLogText ?? "";
                    _consoleOwner = _runningServerName;
                    AppendConsoleLog("=== Server started ===");
                    IsServerRunning = true;
                    IsServerStopping = false;
                    IsForceStopAvailable = false;
                    _uptimeTimer.Start();
                }
            }
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to run server in cmd", ex);
        }
    }

    [RelayCommand]
    public void DownloadMissingJava()
    {
        var url = JavaVersionHelper.AdoptiumDownloadUrl(MissingJavaMajor);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LauncherLog.Error($"Failed to open download url: {url}", ex);
        }
    }

    // Technical Settings (Tab 3: Settings)
    [RelayCommand]
    public async Task BrowseServerJavaAsync()
    {
        var topLevel = Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L10n.T("cs_java_browse"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(L10n.T("ft_java_exe"))
                {
                    Patterns = new[] { "java.exe", "javaw.exe", "java", "*" }
                }
            }
        });

        if (files != null && files.Count > 0)
        {
            var localPath = files[0].Path.LocalPath;
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                ServerJavaPath = localPath;
            }
        }
    }

    [RelayCommand]
    public void SaveServerSettings()
    {
        if (string.IsNullOrWhiteSpace(ActiveServerDirectory)) return;

        try
        {
            ServerCreatorService.SanitizeAndConfigureRunBat(ActiveServerDirectory, ServerJavaPath, ServerRamMb, ServerJvmArgs);
            ServerAllocatedRamDisplay = $"{ServerRamMb} MB";
            ServerSettingsStatusMessage = L10n.T("cs_settings_saved");
            ConfigStatusMessage = L10n.T("cs_settings_saved");
        }
        catch (Exception ex)
        {
            LauncherLog.Error("Failed to save server settings", ex);
            ServerSettingsStatusMessage = string.Format(L10n.T("cs_save_error"), ex.Message);
        }
    }

    // --- Console Commands & Log Streaming (isolated per server) ---
    [RelayCommand]
    public void SendConsoleCommand()
    {
        if (string.IsNullOrWhiteSpace(ConsoleCommandText)) return;
        var cmd = ConsoleCommandText.Trim();
        ConsoleCommandText = "";

        AppendConsoleLog($"> {cmd}");

        if (_serverStdin != null && IsServerRunning)
        {
            try
            {
                _serverStdin.WriteLine(cmd);
                _serverStdin.Flush();
            }
            catch (Exception ex)
            {
                AppendConsoleLog($"[Error: {ex.Message}]");
            }
        }
        else
        {
            AppendConsoleLog("[Server is offline. Start the server to execute commands.]");
        }
    }

    [RelayCommand]
    public void ClearConsole()
    {
        ConsoleLogText = "";
        if (!string.IsNullOrWhiteSpace(_consoleOwner))
            _consoleBuffers[_consoleOwner] = "";
    }

    public void AppendConsoleLog(string line)
    {
        // Route live process output to the running server's buffer when the
        // user is looking at a different server.
        if (IsServerRunning && !string.IsNullOrWhiteSpace(_runningServerName) &&
            !string.Equals(_runningServerName, SelectedServerName, StringComparison.OrdinalIgnoreCase))
        {
            var key = _runningServerName;
            _consoleBuffers.TryGetValue(key, out var existing);
            var next = string.IsNullOrEmpty(existing) ? line : existing + "\n" + line;
            if (next.Length > 200000)
                next = next.Substring(next.Length - 100000);
            _consoleBuffers[key] = next;
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (string.IsNullOrEmpty(ConsoleLogText))
                ConsoleLogText = line;
            else
            {
                if (ConsoleLogText.Length > 200000)
                    ConsoleLogText = ConsoleLogText.Substring(ConsoleLogText.Length - 100000);
                ConsoleLogText += "\n" + line;
            }
            if (!string.IsNullOrWhiteSpace(_consoleOwner))
                _consoleBuffers[_consoleOwner] = ConsoleLogText;
            ConsoleUpdated?.Invoke();
        });
    }

    public async Task LoadLatestLogAsync()
    {
        var dir = ActiveServerDirectory;
        if (string.IsNullOrWhiteSpace(dir)) return;
        var logFile = Path.Combine(dir, "logs", "latest.log");
        if (File.Exists(logFile))
        {
            try
            {
                string text;
                using (var fs = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                {
                    text = await sr.ReadToEndAsync();
                }
                if (text.Length > 150000)
                    text = text.Substring(text.Length - 150000);
                ConsoleLogText = text.Replace("\r\n", "\n");
                if (!string.IsNullOrWhiteSpace(_consoleOwner))
                    _consoleBuffers[_consoleOwner] = ConsoleLogText;
                ConsoleUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                LauncherLog.Warn($"Failed to read latest.log: {ex.Message}");
            }
        }
        else if (!IsServerRunning)
        {
            ConsoleLogText = L10n.T("cs_console_empty");
            ConsoleUpdated?.Invoke();
        }
    }

    public void LoadLatestLog() => _ = LoadLatestLogAsync();
}
