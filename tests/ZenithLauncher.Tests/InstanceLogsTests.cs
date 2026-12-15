using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Logs;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.ViewModels;
using ZenithLauncher.ViewModels.Components;
using static ZenithLauncher.Tests.PluginTestHelpers;

namespace ZenithLauncher.Tests;

public class InstanceLogsTests
{
    [AvaloniaFact]
    public async Task LiveLog_PersistsAfterExitOrCrash_AndSurvivesTabSwitchWithoutFlash()
    {
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var created = await instances.CreateInstanceAsync("CrashLogPack", "1.20.1", "Fabric");
            Assert.NotNull(created);

            // Simulate an exited/crashed profile where HasLaunchedInCurrentSession is still false
            created!.IsRunning = false;
            created.HasLaunchedInCurrentSession = false;

            var logsDir = Path.Combine(ZenithPaths.AppDataDir, "logs");
            Directory.CreateDirectory(logsDir);
            var liveLogPath = Path.Combine(logsDir, $"instance_{created.Id}.log");
            await File.WriteAllLinesAsync(liveLogPath, new[]
            {
                "[12:00:01] [main/INFO]: Loading Minecraft 1.20.1",
                "[12:00:02] [main/WARN]: Missing optional dependency",
                "[12:00:03] [main/ERROR]: Fatal crash during startup"
            });

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            try
            {
                using var editVm = new EditInstanceViewModel(created, mainVm, instances);
                editVm.SelectedTab = "Logs";
                await editVm.RefreshLogsAsync();

                Assert.True(editVm.LogHasContent);
                Assert.Equal(3, editVm.FilteredLogLines.Count);
                Assert.Contains("Fatal crash during startup", editVm.GetFilteredLogTextSnapshot());

                // Switching away from Logs and back must NOT wipe the buffer or flash empty state
                editVm.SelectedTab = "Overview";
                Assert.True(editVm.LogHasContent);
                Assert.Equal(3, editVm.FilteredLogLines.Count);

                // Even after marking HasLaunchedInCurrentSession = true and IsRunning = false
                created.HasLaunchedInCurrentSession = true;
                created.IsRunning = false;
                editVm.SelectedTab = "Logs";
                await editVm.RefreshLogsAsync();

                Assert.True(editVm.LogHasContent);
                Assert.Equal(3, editVm.FilteredLogLines.Count);
            }
            finally
            {
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
        }
    }

    [Fact]
    public void IncrementalLogReader_AppendsOnlyNewLines_AndResetsOnTruncation()
    {
        using var scope = new TempAppDataScope();
        var logPath = Path.Combine(ZenithPaths.AppDataDir, "incremental.log");

        File.WriteAllText(logPath, "[10:00:00] [main/INFO]: Line 1\n[10:00:01] [main/WARN]: Line 2\n", Encoding.UTF8);

        var first = IncrementalLogReader.ReadIncremental(logPath, 0);
        Assert.True(first.FileExists);
        Assert.False(first.WasReset);
        Assert.Equal(2, first.AddedLines.Count);
        Assert.Equal(LogLineLevel.Info, first.AddedLines[0].Level);
        Assert.Equal(LogLineLevel.Warn, first.AddedLines[1].Level);
        Assert.True(first.NewByteOffset > 0);

        // No change -> zero lines read
        var noChange = IncrementalLogReader.ReadIncremental(logPath, first.NewByteOffset);
        Assert.True(noChange.FileExists);
        Assert.False(noChange.WasReset);
        Assert.Empty(noChange.AddedLines);
        Assert.Equal(first.NewByteOffset, noChange.NewByteOffset);

        // Append only 1 new line -> incremental reader returns strictly that line
        File.AppendAllText(logPath, "[10:00:02] [main/ERROR]: Line 3\n", Encoding.UTF8);
        var appended = IncrementalLogReader.ReadIncremental(logPath, noChange.NewByteOffset);
        Assert.True(appended.FileExists);
        Assert.False(appended.WasReset);
        Assert.Single(appended.AddedLines);
        Assert.Equal(LogLineLevel.Error, appended.AddedLines[0].Level);
        Assert.Contains("Line 3", appended.AddedLines[0].Text);

        // Truncate / overwrite file (new launch) -> WasReset = true, reads from start
        File.WriteAllText(logPath, "[11:00:00] [main/INFO]: Fresh run\n", Encoding.UTF8);
        var truncated = IncrementalLogReader.ReadIncremental(logPath, appended.NewByteOffset);
        Assert.True(truncated.FileExists);
        Assert.True(truncated.WasReset);
        Assert.Single(truncated.AddedLines);
        Assert.Contains("Fresh run", truncated.AddedLines[0].Text);
    }

    [AvaloniaFact]
    public async Task EditInstanceLogs_FiltersByLevelAndSearch_AndEnforcesRingBufferLimit()
    {
        bool prevMotion = ZenithMotion.IsEnabled;
        ZenithMotion.SetEnabled(false);
        try
        {
            using var scope = new TempAppDataScope();
            var instances = new InstanceService();
            var accounts = new FakeAccountService();

            var created = await instances.CreateInstanceAsync("FilterRingPack", "1.20.1", "Forge");
            Assert.NotNull(created);

            var logsDir = Path.Combine(ZenithPaths.AppDataDir, "logs");
            Directory.CreateDirectory(logsDir);
            var liveLogPath = Path.Combine(logsDir, $"instance_{created!.Id}.log");

            // Write 4,250 lines (exceeds MaxLogBufferLines = 4000) with mixed levels
            var sb = new StringBuilder(capacity: 200_000);
            for (int i = 1; i <= 4247; i++)
                sb.AppendLine($"[12:00:00] [main/INFO]: Info line #{i}");
            sb.AppendLine("[12:00:01] [main/WARN]: Warning needle alpha");
            sb.AppendLine("[12:00:02] [main/ERROR]: Error needle beta");
            sb.AppendLine("[12:00:03] [main/INFO]: Final info gamma");
            await File.WriteAllTextAsync(liveLogPath, sb.ToString(), Encoding.UTF8);

            var mainVm = new MainWindowViewModel(new FakeLaunchService(), instances, accounts, initializeDiscordRpc: false);
            try
            {
                using var editVm = new EditInstanceViewModel(created, mainVm, instances);
                await editVm.RefreshLogsAsync(ignoreTabCheck: true);

                Assert.True(editVm.LogHasContent);
                Assert.Equal(EditInstanceViewModel.MaxLogBufferLines, editVm.FilteredLogLines.Count);
                Assert.Contains("Final info gamma", editVm.FilteredLogLines[^1].Text);

                editVm.SelectLogFilter("Error");
                Assert.Single(editVm.FilteredLogLines);
                Assert.Contains("Error needle beta", editVm.FilteredLogLines[0].Text);

                editVm.SelectLogFilter("Warn");
                Assert.Single(editVm.FilteredLogLines);
                Assert.Contains("Warning needle alpha", editVm.FilteredLogLines[0].Text);

                editVm.SelectLogFilter("Info");
                Assert.All(editVm.FilteredLogLines, line => Assert.True(line.IsInfo));
                Assert.Contains(editVm.FilteredLogLines, line => line.Text.Contains("Final info gamma"));

                editVm.SelectLogFilter("All");
                editVm.LogSearchQuery = "needle";
                Assert.Equal(2, editVm.FilteredLogLines.Count);
                Assert.Contains("Warning needle alpha", editVm.GetFilteredLogTextSnapshot());
                Assert.Contains("Error needle beta", editVm.GetFilteredLogTextSnapshot());
            }
            finally
            {
                mainVm.PluginsManager.Dispose();
                mainVm.PluginThemeService.Dispose();
            }
        }
        finally
        {
            ZenithMotion.SetEnabled(prevMotion);
        }
    }

    [AvaloniaFact]
    public void ConsoleViewModel_PreservesLogsOnCloseDrawer_AndClearsOnlyExplicitly()
    {
        var consoleVm = new ConsoleViewModel
        {
            HasActiveProcesses = () => false
        };

        consoleVm.OpenConsoleDialog();
        Assert.True(consoleVm.IsConsoleDialogOpen);

        consoleVm.AppendLog("[12:00:00] [main/INFO]: Starting game");
        consoleVm.AppendLog("[12:00:01] [main/ERROR]: Unhandled exception");
        consoleVm.FlushConsolePending();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, consoleVm.ConsoleLogLines.Count);
        Assert.True(consoleVm.ConsoleLogLines[1].IsError);

        // Closing drawer when no process is running must NOT clear logs
        consoleVm.CloseConsoleDialog();
        Assert.False(consoleVm.IsConsoleDialogOpen);
        Assert.Equal(2, consoleVm.ConsoleLogLines.Count);
        Assert.Contains("Unhandled exception", consoleVm.ConsoleLogs);

        // Explicit clear empties the buffer
        consoleVm.ClearConsoleLogs();
        Assert.Empty(consoleVm.ConsoleLogLines);
        Assert.Equal(string.Empty, consoleVm.ConsoleLogs);
    }
}
