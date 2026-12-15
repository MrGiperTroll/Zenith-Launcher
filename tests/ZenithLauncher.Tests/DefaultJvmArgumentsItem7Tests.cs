using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views.Instances;

namespace ZenithLauncher.Tests;

public class DefaultJvmArgumentsItem7Tests
{
    [Theory]
    [InlineData(8, false)]
    [InlineData(11, false)]
    [InlineData(16, true)]
    [InlineData(17, true)]
    [InlineData(21, true)]
    [InlineData(25, true)]
    public void DefaultsMatchLaunchJavaFamily(int javaMajor, bool modern)
    {
        var expected = modern
            ? "-XX:+UseG1GC -XX:MaxGCPauseMillis=50 -Dlog4j2.formatMsgNoLookups=true"
            : "-XX:+UseG1GC -Dlog4j2.formatMsgNoLookups=true -Dsun.java2d.noddraw=true -Dsun.java2d.d3d=false";
        Assert.Equal(expected, LaunchService.GetDefaultJvmArguments(javaMajor));
    }

    [AvaloniaFact]
    public async Task EmptyCustomFlagsShowCopyableDefaultsWithoutSavingThemAsOverrides()
    {
        using var scope = new TempAppDataScope();
        using var instances = new InstanceService();
        var instance = await instances.CreateInstanceAsync("DefaultJvmItem7", "1.21.4", "Vanilla");
        Assert.NotNull(instance);
        var main = new MainWindowViewModel(new FakeLaunchService(), instances, new FakeAccountService(), initializeDiscordRpc: false);
        using var editor = new EditInstanceViewModel(instance, main, instances);
        // Keep this test independent of the host machine's installed Java runtimes.
        editor.EffectiveJavaPath = "missing-item7-java.exe";
        editor.JvmArgs = "";
        var view = new InstanceSettingsTab { DataContext = editor };
        var window = new Window { Content = view, Width = 960, Height = 720 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var defaults = Assert.Single(view.GetVisualDescendants().OfType<SelectableTextBlock>());
            Assert.Equal(LaunchService.GetDefaultJvmArguments(21), defaults.Text);
            var defaultsPanel = Assert.IsType<StackPanel>(defaults.Parent);
            Assert.True(editor.ShowDefaultJvmArgs);
            Assert.True(defaultsPanel.IsVisible);
            Assert.Equal("", editor.JvmArgs);

            editor.JvmArgs = "-Ditem7.custom=true";
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.ShowDefaultJvmArgs);
            Assert.False(defaultsPanel.IsVisible);

            editor.JvmArgs = "   ";
            Dispatcher.UIThread.RunJobs();
            Assert.True(defaultsPanel.IsVisible);
            editor.JvmArgs = "";
            editor.FlushSettings();
            Assert.True(string.IsNullOrWhiteSpace(instance.JvmArgs));
            Assert.DoesNotContain("UseG1GC", instance.JvmArgs ?? "");
        }
        finally
        {
            window.Close();
        }
    }
}
