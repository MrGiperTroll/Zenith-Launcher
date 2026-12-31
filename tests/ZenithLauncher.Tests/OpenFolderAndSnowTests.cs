using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using ZenithLauncher.Controls;
using ZenithLauncher.Models;
using ZenithLauncher.Plugins.BackgroundParticles;
using ZenithLauncher.Services;
using ZenithLauncher.ViewModels;
using ZenithLauncher.Views;
using ZenithLauncher.Views.Dialogs;

namespace ZenithLauncher.Tests;

public class OpenFolderAndSnowTests
{
    [AvaloniaFact]
    public void OpenProfileFolder_WhenDirectoryDoesNotExist_CreatesDirectoryAndInvokesOpener()
    {
        using var scope = new TempAppDataScope();
        var fakeLaunch = new FakeLaunchService();
        var fakeAccounts = new FakeAccountService();
        var instanceService = new InstanceService();

        var vm = new MainWindowViewModel(fakeLaunch, instanceService, fakeAccounts, initializeDiscordRpc: false);
        var openedPaths = new List<string>();
        vm.InstancesManager.FolderOpenHandler = openedPaths.Add;

        var missingProfileDir = Path.Combine(scope.Dir, "instances", "NeverLaunchedProfile");
        Assert.False(Directory.Exists(missingProfileDir));

        var profile = new InstanceModel
        {
            Id = "never-launched-1",
            Name = "NeverLaunchedProfile",
            Version = "1.21.4",
            LoaderType = "Vanilla",
            Path = missingProfileDir
        };

        vm.OpenProfileFolderCommand.Execute(profile);

        Assert.True(Directory.Exists(missingProfileDir));
        Assert.Single(openedPaths);
        Assert.Equal(Path.GetFullPath(missingProfileDir), openedPaths[0]);

        // Subfolder command (e.g. mods) on an unlaunched profile also creates both profile and subfolder
        var missingSubfolderBase = Path.Combine(scope.Dir, "instances", "FreshProfileSubfolder");
        var freshProfile = new InstanceModel
        {
            Id = "never-launched-2",
            Name = "FreshProfileSubfolder",
            Version = "1.21.4",
            LoaderType = "Fabric",
            Path = missingSubfolderBase
        };

        vm.OpenProfileModsFolderCommand.Execute(freshProfile);

        var expectedModsDir = Path.Combine(missingSubfolderBase, "mods");
        Assert.True(Directory.Exists(expectedModsDir));
        Assert.Equal(2, openedPaths.Count);
        Assert.Equal(Path.GetFullPath(expectedModsDir), openedPaths[1]);

        // Empty or whitespace path is ignored safely without throwing
        Assert.False(FolderOpener.EnsureAndOpen(null, openedPaths.Add));
        Assert.False(FolderOpener.EnsureAndOpen("   ", openedPaths.Add));
        Assert.Equal(2, openedPaths.Count);
    }

    [Fact]
    public void LegacyConfigWithSnowMaxHeight_DeserializesWithoutError()
    {
        const string legacyJson = """
            {
              "ParticleType": "Snow",
              "SnowPhysicsEnabled": true,
              "SnowAccumulationRate": 1.6,
              "SnowMaxHeight": 18.0
            }
            """;

        var cfg = JsonSerializer.Deserialize(legacyJson, LauncherJsonContext.Default.LauncherConfigData);

        Assert.NotNull(cfg);
        Assert.Equal("Snow", cfg!.ParticleType);
        Assert.True(cfg.SnowPhysicsEnabled);
        Assert.Equal(1.6, cfg.SnowAccumulationRate, 3);
        Assert.Equal(18.0, cfg.SnowMaxHeight, 3);
    }

    [Fact]
    public void EvenSettling_UsesStableIndependentSurfaceDecisions()
    {
        Assert.False(new ParticleSettings().SnowEvenSettlingEnabled);
        int passed = 0, lower = 0;
        for (int i = 1; i <= 4096; i++)
        {
            float phase = i * 0.0015f;
            bool skip = ParticleOverlayControl.ParticleVisualHandler.PassesEdge(phase, 17);
            Assert.Equal(skip, ParticleOverlayControl.ParticleVisualHandler.PassesEdge(phase, 17));
            if (!skip) continue;
            passed++;
            if (!ParticleOverlayControl.ParticleVisualHandler.PassesEdge(phase, 29)) lower++;
        }
        Assert.InRange(passed, 2200, 2650);
        Assert.InRange(lower, 800, 1200);
    }

    [Fact]
    public void SnowDriftPhysics_RespectsOrganicHeightCap_AndClearsSmoothlyAlongSegment()
    {
        using var scope = new TempAppDataScope();
        var prevOverride = ParticlePaths.AppDataDirOverride;
        ParticlePaths.AppDataDirOverride = ZenithPaths.AppDataDir;
        try
        {

        var surface = new ParticleOverlayControl.DriftSurface
        {
            PageKey = "Profiles",
            SurfaceId = "test_card",
            CapSeed = 11421,
            Left = 0f,
            Top = 300f,
            Right = 240f,
            Bottom = 360f
        };
        ParticleOverlayControl.ParticleVisualHandler.EnsureSurfaceWidth(surface, 240f);
        var capsA = ParticleOverlayControl.ParticleVisualHandler.EnsureHeightCapsAllocated(surface);

        // Verify different session seeds produce genuinely distinct undulating cap profiles
        var otherSession = new ParticleOverlayControl.DriftSurface
        {
            PageKey = "Profiles",
            SurfaceId = "test_card",
            CapSeed = 98231,
            Left = 0f,
            Top = 300f,
            Right = 240f,
            Bottom = 360f
        };
        ParticleOverlayControl.ParticleVisualHandler.EnsureSurfaceWidth(otherSession, 240f);
        var capsB = ParticleOverlayControl.ParticleVisualHandler.EnsureHeightCapsAllocated(otherSession);
        Assert.NotEqual(capsA[15], capsB[15]);

        // Accumulate heavily across the surface (10..50) so columns reach saturation softly without a flat scissors cut
        for (int round = 0; round < 60; round++)
        {
            for (int c = 10; c <= 50; c += 2)
            {
                ParticleOverlayControl.ParticleVisualHandler.DepositGaussian(surface, c, 4.0f);
                ParticleOverlayControl.ParticleVisualHandler.RelaxLocal(surface, c);
            }
        }
        for (int i = 0; i < 20; i++)
        {
            ParticleOverlayControl.ParticleVisualHandler.DepositGaussian(surface, 56, 3.0f);
            ParticleOverlayControl.ParticleVisualHandler.RelaxLocal(surface, 56);
        }

        // Organic ceiling bounds growth (< 32px) while retaining natural undulating relief (> 1.5px peak/trough spread)
        Assert.InRange(surface.MaxHeight, 14.0f, 32.0f);
        float minInterior = float.MaxValue;
        float maxInterior = float.MinValue;
        for (int c = 10; c <= 50; c++)
        {
            Assert.True(surface.Heights![c] <= capsA[c] + 0.05f, $"Cell {c} exceeded local organic cap ({surface.Heights[c]:F2} > {capsA[c]:F2})");
            if (surface.Heights[c] < minInterior) minInterior = surface.Heights[c];
            if (surface.Heights[c] > maxInterior) maxInterior = surface.Heights[c];
        }
        Assert.True(maxInterior - minInterior > 1.5f, $"Expected natural uneven drift relief (> 1.5px variance), got {(maxInterior - minInterior):F2}px");

        // Verify v5 float persistence round-trip preserves organic profile intact
        var store = new Dictionary<string, Dictionary<string, ParticleOverlayControl.DriftSurface>>(StringComparer.Ordinal)
        {
            ["Profiles"] = new Dictionary<string, ParticleOverlayControl.DriftSurface>(StringComparer.Ordinal)
            {
                ["test_card"] = surface
            }
        };
        var saved = new WeatherAccumulationData { Version = 5 };
        ParticleOverlayControl.ParticleVisualHandler.PackFloatStoreIntoMode(saved, "Snow", store);
        WeatherAccumulationStore.Save(saved);

        var reloaded = WeatherAccumulationStore.Load();
        Assert.True(reloaded.FloatModes.ContainsKey("Snow"));
        var restored = new ParticleOverlayControl.DriftSurface { PageKey = "Profiles", SurfaceId = "test_card", CapSeed = 11421 };
        ParticleOverlayControl.ParticleVisualHandler.EnsureSurfaceWidth(restored, 240f);
        ParticleOverlayControl.ParticleVisualHandler.UnpackFloatsIntoSurface(
            restored,
            reloaded.FloatModes["Snow"]["Profiles"]["test_card"]);
        Assert.Equal(surface.MaxHeight, restored.MaxHeight, 2);

        // Clear snow across the center pile along the surface top (x: 102 -> 142, y: 296)
        float outerHeightBefore = surface.Heights![58];
        for (int pass = 0; pass < 3; pass++)
        {
            var clearResult = ParticleOverlayControl.ParticleVisualHandler.ClearSnowSegment(
                surface,
                x0: 102f,
                y0: 296f,
                x1: 142f,
                y1: 296f,
                dt: 0.016f);

            if (pass == 0)
            {
                Assert.True(clearResult.Modified);
                Assert.True(clearResult.ClearedMass > 5.0f);
            }
        }

        Assert.True(surface.Heights[30] < 1.0f, $"Expected swept center cell to be cleared, got {surface.Heights[30]:F2}px");
        Assert.Equal(outerHeightBefore, surface.Heights[58], 2);

        // Verify organic cap range (~45%..100%) and smooth rebuilding when SnowMaxHeight is reduced
        Assert.InRange(capsA.Min(), 24.0f * 0.42f, 24.0f * 0.56f);
        Assert.InRange(capsA.Max(), 24.0f * 0.90f, 24.05f);

        surface.TargetMaxHeightPx = 10.0f;
        var reducedCaps = ParticleOverlayControl.ParticleVisualHandler.EnsureHeightCapsAllocated(surface);
        Assert.InRange(reducedCaps.Min(), 10.0f * 0.42f, 10.0f * 0.56f);
        Assert.InRange(reducedCaps.Max(), 10.0f * 0.90f, 10.05f);

        // First relaxation step settles smoothly without abruptly snapping straight to the cap
        float prevPeak = surface.MaxHeight;
        Assert.True(prevPeak > 11.0f);
        Assert.True(ParticleOverlayControl.ParticleVisualHandler.RelaxSurfaceStep(surface, reverse: false));
        Assert.True(surface.MaxHeight < prevPeak && surface.MaxHeight > reducedCaps.Max(),
            $"Expected gradual settling instead of flat scissors cut (prev={prevPeak:F2}, after1={surface.MaxHeight:F2}, capMax={reducedCaps.Max():F2})");

        for (int step = 0; step < 60; step++)
            ParticleOverlayControl.ParticleVisualHandler.RelaxSurfaceStep(surface, (step & 1) == 1);

        Assert.True(surface.MaxHeight <= reducedCaps.Max() + 0.05f);
        Assert.True(surface.Heights![56] <= reducedCaps[56] + 0.05f);
        }
        finally
        {
            ParticlePaths.AppDataDirOverride = prevOverride;
        }
    }

    [AvaloniaFact]
    public void ModalsHost_WhenModalIsOpen_TriggersModalOcclusionDetection()
    {
        using var scope = new TempAppDataScope();
        var fakeLaunch = new FakeLaunchService();
        var fakeAccounts = new FakeAccountService();
        var instanceService = new InstanceService();

        var vm = new MainWindowViewModel(fakeLaunch, instanceService, fakeAccounts, initializeDiscordRpc: false);
        var host = new ModalsHostControl
        {
            DataContext = vm
        };

        var win = new Avalonia.Controls.Window
        {
            Width = 900,
            Height = 600,
            Content = host
        };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            Assert.False(MainWindow.HasVisibleModalOverlay(host));

            vm.IsDeleteConfirmOpen = true;
            Dispatcher.UIThread.RunJobs();

            Assert.True(MainWindow.HasVisibleModalOverlay(host));

            vm.IsDeleteConfirmOpen = false;
            Dispatcher.UIThread.RunJobs();

            Assert.False(MainWindow.HasVisibleModalOverlay(host));
        }
        finally
        {
            win.Close();
        }
    }
}
