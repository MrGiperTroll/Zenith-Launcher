using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Xunit;
using ZenithLauncher.PluginApi;
using ZenithLauncher.Services;
using ZenithLauncher.Services.Plugins;

namespace ZenithLauncher.Tests;

internal static class PluginTestHelpers
{
    public static PluginHostBridge CreateTestHost(
        IInstanceService instances,
        IAccountService accounts,
        List<string>? toasts = null,
        List<(string Title, string Message)>? dialogs = null,
        List<string>? clipboardCopies = null,
        PluginManager? managerForConfigSync = null)
    {
        return new PluginHostBridge(
            instances,
            accounts,
            showToast: msg => toasts?.Add(msg),
            showDialog: (t, m) => dialogs?.Add((t, m)),
            copyToClipboard: txt => clipboardCopies?.Add(txt),
            onConfigUpdated: managerForConfigSync != null
                ? (id, k, v) => managerForConfigSync.SyncExternalConfigUpdate(id, k, v)
                : null,
            getLauncherVersion: () => "Zenith Test");
    }

    public static string FindZenithLauncherProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ZenithLauncher.csproj")))
                return dir.FullName;
            var candidate = Path.Combine(dir.FullName, "ZenithLauncher", "ZenithLauncher.csproj");
            if (File.Exists(candidate))
                return Path.Combine(dir.FullName, "ZenithLauncher");
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate ZenithLauncher project folder.");
    }

    public static string EnsureSampleDotNetPluginBuilt()
    {
        var projDir = FindZenithLauncherProjectDir();
        var sampleDir = Path.Combine(projDir, "tests", "ZenithLauncher.Tests", "Fixtures", "DotNetSamplePlugin");
        var sampleCsproj = Path.Combine(sampleDir, "DotNetSamplePlugin.csproj");
        var dllPath = Path.Combine(sampleDir, "bin", "Release", "net10.0", "DotNetSamplePlugin.dll");
        if (File.Exists(dllPath))
            return dllPath;

        var psi = new ProcessStartInfo("dotnet", $"build \"{sampleCsproj}\" -c Release --disable-build-servers -nr:false")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet build for sample plugin.");
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.True(proc.ExitCode == 0, $"DotNetSamplePlugin build failed:\n{stdout}\n{stderr}");
        Assert.True(File.Exists(dllPath), $"Expected sample plugin dll at {dllPath}");
        return dllPath;
    }

    public static string EnsureV2TestPluginBuilt()
    {
        var projDir = FindZenithLauncherProjectDir();
        var v2Dir = Path.Combine(projDir, "tests", "ZenithLauncher.Tests", "Fixtures", "V2TestPlugin");
        var v2Csproj = Path.Combine(v2Dir, "V2TestPlugin.csproj");
        var dllPath = Path.Combine(v2Dir, "bin", "Debug", "net10.0-windows", "V2TestPlugin.dll");

        var sourceTime = File.GetLastWriteTimeUtc(Path.Combine(v2Dir, "V2TestPlugin.cs"));
        if (File.Exists(dllPath) && File.GetLastWriteTimeUtc(dllPath) >= sourceTime)
            return dllPath;

        var apiDll = Path.Combine(projDir, "PluginApi", "bin", "Debug", "net10.0", "ZenithLauncher.PluginApi.dll");
        var hostDll = Path.Combine(projDir, "bin", "Debug", "net10.0-windows", "Zenith Launcher.dll");
        var extraFlags = File.Exists(apiDll) && File.Exists(hostDll) ? "--no-dependencies " : string.Empty;

        var psi = new ProcessStartInfo("dotnet", $"build \"{v2Csproj}\" -c Debug {extraFlags}--disable-build-servers -nr:false -m:1")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet build for V2TestPlugin.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        Assert.True(proc.ExitCode == 0, $"V2TestPlugin build failed:\n{stdout}\n{stderr}");
        Assert.True(File.Exists(dllPath), $"Expected V2TestPlugin dll at {dllPath}");
        return dllPath;
    }

    public static string ResolveBundledPluginsDir()
    {
        var outputBundled = Path.Combine(AppContext.BaseDirectory, "BundledPlugins");
        if (Directory.Exists(outputBundled))
            return outputBundled;

        var projBundled = Path.Combine(FindZenithLauncherProjectDir(), "bin", "Debug", "net10.0-windows", "BundledPlugins");
        if (Directory.Exists(projBundled))
            return projBundled;

        throw new DirectoryNotFoundException("Could not locate staged BundledPlugins directory.");
    }

    public static async Task CreateFakeFabricModJarAsync(
        string modsDir,
        string fileName,
        string id,
        string name,
        string version,
        bool enabled = true)
    {
        Directory.CreateDirectory(modsDir);
        var actualName = enabled
            ? fileName
            : (fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? fileName : fileName + ".disabled");
        var fullPath = Path.Combine(modsDir, actualName);

        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("fabric.mod.json");
        await using var writer = new StreamWriter(entry.Open());
        var payload = System.Text.Json.JsonSerializer.Serialize(new { id, name, version });
        await writer.WriteAsync(payload);
    }

    public static IEnumerable<T> FindControls<T>(Control root) where T : Control
    {
        if (root is T match)
            yield return match;

        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is Control childCtrl)
                {
                    foreach (var hit in FindControls<T>(childCtrl))
                        yield return hit;
                }
            }
        }
        else if (root is Decorator dec && dec.Child is Control decChild)
        {
            foreach (var hit in FindControls<T>(decChild))
                yield return hit;
        }
        else if (root is ContentControl cc && cc.Content is Control contentCtrl)
        {
            foreach (var hit in FindControls<T>(contentCtrl))
                yield return hit;
        }
    }

    public static string ReadButtonText(Button btn)
    {
        if (btn.Content is string s)
            return s;
        if (btn.Content is Control c)
            return string.Join(" ", ExtractAllTextBlocks(c)).Trim();
        return btn.Content?.ToString() ?? string.Empty;
    }

    public static void TriggerButtonClick(Button btn) =>
        btn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), "Timed out waiting for async UI/plugin condition.");
    }

    public static IEnumerable<string> ExtractAllTextBlocks(Control root)
    {
        if (root is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            yield return tb.Text;

        if (root is Panel panel)
        {
            foreach (var child in panel.Children)
                foreach (var s in ExtractAllTextBlocks(child))
                    yield return s;
        }
        else if (root is Decorator dec && dec.Child is Control c)
        {
            foreach (var s in ExtractAllTextBlocks(c))
                yield return s;
        }
        else if (root is ContentControl cc && cc.Content is Control contentCtrl)
        {
            foreach (var s in ExtractAllTextBlocks(contentCtrl))
                yield return s;
        }
    }
}

internal sealed class FakeManagedUiRuntime : IPluginRuntime
{
    private readonly string _id;

    public FakeManagedUiRuntime(string id) => _id = id;
    public Action<IPluginHost>? OnLoad { get; init; }
    public Action? OnDisposeInstance { get; init; }
    public Window? CapturedMainWindow { get; private set; }

    public PluginRuntimeKind Kind => PluginRuntimeKind.ManagedDll;
    public bool CanHandle(string filePath) => filePath.EndsWith($"{_id}.dll", StringComparison.OrdinalIgnoreCase);

    public PluginMetadataProbeResult ProbeMetadata(string filePath) => new()
    {
        Manifest = new PluginManifest
        {
            Id = _id,
            Name = "Managed UI Fixture",
            Version = "1.0.0",
            RuntimeKind = PluginRuntimeKind.ManagedDll,
            SourcePath = filePath,
            FileName = Path.GetFileName(filePath),
            FileHash = JsPluginRuntime.ComputeFileSha256(filePath)
        }
    };

    public IPluginInstance Load(string filePath, string fileHash, IPluginHost host, Action<string, Exception> onRuntimeError)
    {
        OnLoad?.Invoke(host);
        CapturedMainWindow = host.GetMainWindow();
        host.RegisterSidebarPage(new PluginSidebarPageDescriptor
        {
            Id = "dotnet-page",
            Title = ".NET Page",
            Factory = () => new Border { Child = new TextBlock { Text = "Managed Sidebar" } }
        });
        host.RegisterHomeWidget(new PluginHomeWidgetDescriptor
        {
            Id = "dotnet-home",
            Title = ".NET Widget",
            Placement = HomeWidgetPlacement.Top,
            Factory = () => new Border { Child = new TextBlock { Text = "Managed Widget" } }
        });
        host.RegisterInstanceTab(new PluginInstanceTabDescriptor
        {
            Id = "dotnet-tab",
            Title = ".NET Tab",
            Factory = inst => new Border { Child = new TextBlock { Text = inst.Name } }
        });
        host.RegisterOverlayControl(new PluginOverlayDescriptor
        {
            Id = "dotnet-overlay",
            ZIndex = 42,
            IsHitTestVisible = false,
            Factory = () => new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top }
        });

        return new FakeManagedPluginInstance(ProbeMetadata(filePath).Manifest, OnDisposeInstance);
    }

    public void Dispose() { }

    private sealed class FakeManagedPluginInstance : IPluginInstance
    {
        private readonly Action? _dispose;
        public FakeManagedPluginInstance(PluginManifest manifest, Action? dispose) => (Manifest, _dispose) = (manifest, dispose);
        public PluginManifest Manifest { get; }
        public IReadOnlyList<PluginSettingSchema> SettingsSchema => Array.Empty<PluginSettingSchema>();
        public IReadOnlyList<PluginProfileActionDefinition> ProfileActions => Array.Empty<PluginProfileActionDefinition>();
        public bool SubscribesToLogReceived => false;
        public Task<BeforeLaunchContext> InvokeBeforeGameLaunchAsync(BeforeLaunchContext context, CancellationToken ct = default) => Task.FromResult(context);
        public Task InvokeGameLaunchedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
        public Task InvokeGameExitedAsync(PluginInstanceInfo instance, int exitCode) => Task.CompletedTask;
        public void InvokeLogReceived(string line) { }
        public Task InvokeInstanceCreatedAsync(PluginInstanceInfo instance) => Task.CompletedTask;
        public Task InvokeInstanceDeletedAsync(string instanceId) => Task.CompletedTask;
        public void NotifySettingChanged(string key, object? value) { }
        public Task InvokeSettingButtonAsync(string key) => Task.CompletedTask;
        public void Dispose() => _dispose?.Invoke();
    }
}
