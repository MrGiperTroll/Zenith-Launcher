using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;

namespace ZenithLauncher.Tests;

public class JavaPathTests
{
    [AvaloniaFact]
    public async Task EditInstanceView_DisplaysRealJavaPathInTextBoxText_AndManualEditSwitchesToCustom()
    {
        using var scope = new TempAppDataScope();
        var java21Bin = Path.Combine(scope.Dir, "runtime", "jdk-21", "bin");
        Directory.CreateDirectory(java21Bin);
        var resolvedJavaExe = Path.Combine(java21Bin, "javaw.exe");
        await File.WriteAllTextAsync(resolvedJavaExe, "stub", TestContext.Current.CancellationToken);

        var customBin = Path.Combine(scope.Dir, "custom-jdk", "bin");
        Directory.CreateDirectory(customBin);
        var customJavaExe = Path.Combine(customBin, "javaw.exe");
        await File.WriteAllTextAsync(customJavaExe, "custom", TestContext.Current.CancellationToken);

        var cfg = new LauncherConfigData
        {
            JavaMode = "Recommended",
            Java21Path = resolvedJavaExe
        };
        File.WriteAllText(
            ZenithPaths.ConfigFilePath,
            System.Text.Json.JsonSerializer.Serialize(cfg, LauncherJsonContext.Default.LauncherConfigData));
        LauncherConfigData.ResetCacheForTests();

        var instanceService = new InstanceService();
        var instance = await instanceService.CreateInstanceAsync("JavaPathTest", "1.21.4", "Vanilla");
        Assert.NotNull(instance);

        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instanceService, new FakeAccountService(), initializeDiscordRpc: false);
        var editVm = new EditInstanceViewModel(instance, mainVm, instanceService);
        editVm.SelectedTab = "Settings";

        var view = new EditInstanceView
        {
            DataContext = editVm
        };

        var window = new Window
        {
            Width = 960,
            Height = 720,
            Content = view
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var javaTextBox = view.GetVisualDescendants()
                .OfType<TextBox>()
                .Single(tb => string.Equals(tb.PlaceholderText, editVm.JavaPlaceholderPath, StringComparison.Ordinal));

            // Real literal path must be in TextBox.Text (selectable/copyable), not hidden in PlaceholderText
            Assert.Equal(resolvedJavaExe, javaTextBox.Text);
            Assert.Equal("Recommended", editVm.SelectedJavaMode);
            Assert.NotEqual(resolvedJavaExe, javaTextBox.PlaceholderText);

            // Typing a custom path updates CustomJavaPath & switches to Custom without reverting
            javaTextBox.Text = customJavaExe;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Custom", editVm.SelectedJavaMode);
            Assert.Equal(customJavaExe, editVm.CustomJavaPath);
            Assert.Equal(customJavaExe, javaTextBox.Text);

            // Closing saves override to InstanceModel cleanly
            await editVm.CloseCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Custom", instance.JavaMode);
            Assert.Equal(customJavaExe, instance.CustomJavaPath);
        }
        finally
        {
            editVm.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LauncherSettingsView_ShowsJavaSlotsInText_AndLocalizedEmptyPlaceholder()
    {
        using var scope = new TempAppDataScope();
        var java21Bin = Path.Combine(scope.Dir, "runtime", "jdk-21", "bin");
        Directory.CreateDirectory(java21Bin);
        var java21Exe = Path.Combine(java21Bin, "javaw.exe");
        await File.WriteAllTextAsync(java21Exe, "stub", TestContext.Current.CancellationToken);

        var cfg = new LauncherConfigData
        {
            JavaMode = "Recommended",
            Java21Path = java21Exe,
            Java25Path = string.Empty
        };
        File.WriteAllText(
            ZenithPaths.ConfigFilePath,
            System.Text.Json.JsonSerializer.Serialize(cfg, LauncherJsonContext.Default.LauncherConfigData));
        LauncherConfigData.ResetCacheForTests();

        var instanceService = new InstanceService();
        var mainVm = new MainWindowViewModel(new FakeLaunchService(), instanceService, new FakeAccountService(), initializeDiscordRpc: false);
        var settingsVm = mainVm.LauncherSettingsVm;
        settingsVm.SwitchSettingsTab("Java");
        settingsVm.Java21Location = java21Exe;
        settingsVm.Java25Location = string.Empty;
        settingsVm.UpdateJavaDisplay();

        var view = new LauncherSettingsView
        {
            DataContext = settingsVm
        };

        var window = new Window
        {
            Width = 1000,
            Height = 760,
            Content = view
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var expectedPlaceholder = L10n.T("java_path_placeholder");
            var javaInputs = view.GetVisualDescendants()
                .OfType<TextBox>()
                .Where(tb => string.Equals(tb.PlaceholderText, expectedPlaceholder, StringComparison.Ordinal))
                .ToList();

            Assert.Equal(6, javaInputs.Count);
            Assert.Contains(javaInputs, tb => string.Equals(tb.Text, java21Exe, StringComparison.Ordinal));
            Assert.Contains(javaInputs, tb => string.IsNullOrEmpty(tb.Text));
            Assert.Equal(java21Exe, settingsVm.EffectiveJavaPath);
        }
        finally
        {
            window.Close();
        }
    }
}
