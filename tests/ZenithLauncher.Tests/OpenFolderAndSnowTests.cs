using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using SkiaSharp;
using Avalonia.Headless.XUnit;
using ZenithLauncher.PluginApi;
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
    public void RearOcclusionClipsOnlyCoveredPixelsAndFrontRemainsVisible()
    {
        var surface = SnowEdge(20, 17);
        surface.PageKey = "Profiles";
        surface.Left = 20; surface.Right = 80; surface.Bottom = 80;
        surface.CornerRadiusLeft = surface.CornerRadiusRight = 6;
        surface.HasClipRect = true;
        surface.ClipLeft = 22; surface.ClipRight = 75;
        surface.ClipTop = 20; surface.ClipBottom = 70;

        var overlap = SnowEdge(30, 18);
        overlap.PageKey = "Profiles";
        overlap.Left = 55; overlap.Right = 90; overlap.Bottom = 55;
        var synthetic = SnowEdge(85, 19);
        synthetic.PageKey = "Profiles"; synthetic.IsSynthetic = true;
        var hidden = SnowEdge(5, 20);
        hidden.PageKey = "Profiles"; hidden.IsVisibleInFrame = false;
        var foreign = SnowEdge(5, 21);
        foreign.PageKey = "Settings:Appearance";

        using var geometry = new ParticleOverlayControl.ParticleVisualHandler.DepthOcclusionGeometry();
        geometry.Rebuild([surface, overlap, synthetic, hidden, foreign], "Profiles");
        Assert.True(geometry.Path.Contains(30, 35));
        Assert.True(geometry.Path.Contains(65, 40)); // union, no overlap hole
        Assert.False(geometry.Path.Contains(19, 35)); // viewport cut respected
        Assert.False(geometry.Path.Contains(30, 75));
        Assert.False(geometry.Path.Contains(30, 88)); // floor isn't an occluder
        Assert.False(geometry.Path.Contains(30, 10)); // inactive/hidden cards

        using var bitmap = new SKBitmap(100, 100);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.ClipPath(geometry.Path, SKClipOperation.Difference, antialias: true);
        canvas.DrawRect(new SKRect(18, 32, 30, 40), paint);
        canvas.Restore();
        Assert.Equal(255, bitmap.GetPixel(19, 35).Alpha);
        Assert.Equal(0, bitmap.GetPixel(26, 35).Alpha); // only covered part is hidden
        canvas.DrawRect(new SKRect(18, 32, 30, 40), paint); // front pass
        Assert.Equal(255, bitmap.GetPixel(26, 35).Alpha);
    }

    [Fact]
    public void DepthSelectionIsStableAndIndependentOfEvenLandingDistribution()
    {
        var edges = Enumerable.Range(0, 5).Select(i => SnowEdge(20 + i * 30, 17 + i)).ToList();
        var all = new int[edges.Count];
        var rear = new int[edges.Count];
        for (uint seed = 1; seed <= 4096; seed++)
        {
            bool isRear = ParticleOverlayControl.ParticleVisualHandler.IsRearDepth(seed);
            var target = ParticleOverlayControl.ParticleVisualHandler.ChooseLandingTarget(edges[0], edges, 30, 200, seed, null);
            var ix = edges.IndexOf(target);
            all[ix]++;
            if (isRear) rear[ix]++;
            foreach (var edge in edges.TakeWhile(e => e.Top <= target.Top))
            {
                Assert.Equal(isRear, ParticleOverlayControl.ParticleVisualHandler.IsRearDepth(seed));
                Assert.Same(target, ParticleOverlayControl.ParticleVisualHandler.ChooseLandingTarget(edge, edges, 30, 200, seed, target));
            }
        }

        Assert.InRange(rear.Sum(), 1720, 1980);
        Assert.All(all, count => Assert.InRange(count, 730, 910));
        for (int i = 0; i < all.Length; i++)
            Assert.InRange((double)rear[i] / all[i], 0.38, 0.52);
    }

    [Theory]
    [InlineData(320f, 15.5f, 24f)]
    [InlineData(1000f, 15.5f, 24f)]
    [InlineData(320f, 11f, 24f)]
    [InlineData(320f, 15.5f, 6f)]
    [InlineData(320f, 23.25f, 48f)]
    public void LeafPiles_ThousandsOfLandingsAndOldPersistedStripesStayBounded(
        float width, float spriteSize, float height)
    {
        var limits = new ParticleOverlayControl.ParticleVisualHandler.LeafPileLimits(width, spriteSize, height);
        var leaves = new List<SettledLeaf>();
        var rng = new Random(436);
        int rejected = 0;
        for (int i = 0; i < 15000; i++)
        {
            float x = 3 + (float)rng.NextDouble() * (width - 6);
            float scale = 0.8f + (float)rng.NextDouble() * 0.4f;
            float top = limits.StackTop(leaves, leaves.Count, x, out int neighbors);
            if (!limits.HasRoom(leaves.Count, neighbors, top, scale)) { rejected++; continue; }
            leaves.Add(new SettledLeaf { RelX = x, Scale = scale, OffsetY = top, TargetOffsetY = top });
        }
        Assert.InRange(leaves.Count, 1, limits.Capacity);
        Assert.True(rejected > 14000);
        Assert.All(leaves, leaf => Assert.InRange(leaf.TargetOffsetY, 0f, limits.MaxOffset(leaf.Scale)));
        Assert.True(leaves.Count < (int)(width * 0.75f)); // old card cap; floor was even higher

        // Old saved leaves may contain a tall chain and high density. Re-layout
        // reconstructs support in insertion order without keeping suspended leaves.
        var old = Enumerable.Range(0, 480).Select(i => new SettledLeaf
        {
            RelX = width * 0.5f + (i % 5) * 0.1f,
            Scale = 1, OffsetY = i * 2.35f, TargetOffsetY = i * 2.35f, Alpha = 215
        }).ToList();
        Assert.True(ParticleOverlayControl.ParticleVisualHandler.NormalizeLeafPile(old, limits, 3, width - 3, snap: true));
        Assert.InRange(old.Count, 1, limits.Layers);
        Assert.All(old, leaf => Assert.InRange(leaf.OffsetY, 0f, limits.MaxOffset(leaf.Scale)));
        Assert.Equal(0f, old[0].OffsetY);
        Assert.False(ParticleOverlayControl.ParticleVisualHandler.NormalizeLeafPile(old, limits, 3, width - 3, snap: true));
    }

    [Fact]
    public void LeafPiles_ActualLeafCollisionPassesSaturatedUpperSurfaceAndRecyclesFullFloor()
    {
        // Exercise the real collision routine including its legacy-mode routing.
        // ParticleItem remains a private renderer implementation type.
        const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance;
        var handler = new ParticleOverlayControl.ParticleVisualHandler(new ParticleOverlayControl.SharedPhysicsBridge());
        var particleType = typeof(ParticleOverlayControl).GetNestedType("ParticleItem", System.Reflection.BindingFlags.NonPublic)!;
        var collision = handler.GetType().GetMethod("TryCollideAndDepositLeaf", PrivateInstance)!;
        bool Hit(ParticleOverlayControl.DriftSurface surface)
        {
            object particle = Activator.CreateInstance(particleType)!;
            particleType.GetField("X")!.SetValue(particle, 20f);
            particleType.GetField("Y")!.SetValue(particle, surface.Top + 0.5f);
            particleType.GetField("PrevY")!.SetValue(particle, surface.Top - 20f);
            particleType.GetField("SizeScale")!.SetValue(particle, 1f);
            particleType.GetField("AlphaScale")!.SetValue(particle, 1f);
            return (bool)collision.Invoke(handler, [surface, particle, 0f, 55f])!;
        }

        var upper = new ParticleOverlayControl.DriftSurface { Width = 320, Right = 320, Top = 100 };
        Assert.True(Hit(upper));
        Assert.True(Hit(upper));
        Assert.False(Hit(upper));
        Assert.Equal(2, upper.Leaves!.Count);
        var lower = new ParticleOverlayControl.DriftSurface { Width = 320, Right = 320, Top = 160 };
        Assert.True(Hit(lower));
        Assert.Single(lower.Leaves!);
        var floor = new ParticleOverlayControl.DriftSurface { Width = 320, Right = 320, Top = 300, IsSynthetic = true };
        for (int i = 0; i < 1000; i++) Assert.True(Hit(floor));
        Assert.Equal(2, floor.Leaves!.Count);
        Assert.InRange(floor.Leaves.Max(x => x.TargetOffsetY), 0f, 6f);
    }

    [Fact]
    public void LeafPiles_ResizeAndUnsupportedUpperLayersReflowWithoutArtificialStacking()
    {
        var limits = new ParticleOverlayControl.ParticleVisualHandler.LeafPileLimits(80, 15.5f, 24);
        var leaves = new List<SettledLeaf>
        {
            new() { RelX = 20, Scale = 1, OffsetY = 8, TargetOffsetY = 8 },
            new() { RelX = 21, Scale = 1, OffsetY = 10, TargetOffsetY = 10 },
            new() { RelX = 22, Scale = 1, OffsetY = 14, TargetOffsetY = 14 }
        };
        int shed = 0;
        Assert.True(ParticleOverlayControl.ParticleVisualHandler.NormalizeLeafPile(leaves, limits, 3, 77, snap: false, _ => shed++));
        Assert.Equal(1, shed);
        Assert.Equal(2, leaves.Count);
        Assert.Equal(0f, leaves[0].TargetOffsetY);
        leaves.RemoveAt(0); // support is displaced by wind/cursor
        Assert.True(ParticleOverlayControl.ParticleVisualHandler.NormalizeLeafPile(leaves, limits, 3, 77, snap: false));
        Assert.Equal(0f, leaves[0].TargetOffsetY);
        Assert.True(leaves[0].IsSettling);
        Assert.InRange(leaves[0].OffsetY, 0, limits.MaxOffset(1));
    }

    [Fact]
    public void DepthOcclusionCacheReusesFrameGeometryAndFollowsMovingClippedCards()
    {
        var bridge = new ParticleOverlayControl.SharedPhysicsBridge();
        var handler = new ParticleOverlayControl.ParticleVisualHandler(bridge);
        static PluginColliderSnapshot Surface(float left, bool visible = true) => new()
        {
            PageKey = "Profiles", SurfaceId = "depth-card", Left = left, Right = left + 40,
            Top = 25, Bottom = 60, IsVisible = visible, IsScopeActive = visible,
            HasClipRect = true, ClipLeft = 0, ClipTop = 0, ClipRight = 100, ClipBottom = 100
        };
        bridge.PublishSnapshots([Surface(20)]);
        handler.SyncSurfacesFromBridge("Profiles");
        using var geometry = handler.GetDepthOcclusion();
        Assert.True(geometry.Path.Contains(30, 35));
        Assert.Equal(1, geometry.BuildCount);
        for (int i = 0; i < 240; i++)
        {
            handler.SyncSurfacesFromBridge("Profiles"); // no new snapshot
            Assert.Same(geometry, handler.GetDepthOcclusion());
        }
        Assert.Equal(1, geometry.BuildCount);

        bridge.PublishSnapshots([Surface(-20)]);
        handler.SyncSurfacesFromBridge("Profiles");
        Assert.Same(geometry, handler.GetDepthOcclusion());
        Assert.Equal(2, geometry.BuildCount);
        Assert.True(geometry.Path.Contains(10, 35));
        Assert.False(geometry.Path.Contains(-10, 35));
        Assert.False(geometry.Path.Contains(30, 35));

        bridge.PublishSnapshots([Surface(20, false)]);
        handler.SyncSurfacesFromBridge("Profiles");
        Assert.Same(geometry, handler.GetDepthOcclusion());
        Assert.True(geometry.Path.IsEmpty);
        Assert.Equal(3, geometry.BuildCount);
    }

    [Fact]
    public void CatalogSnow_StaysOnBothLivePanelsThroughReversalAndRest()
    {
        var bridge = new ParticleOverlayControl.SharedPhysicsBridge();
        var handler = new ParticleOverlayControl.ParticleVisualHandler(bridge);
        static PluginColliderSnapshot Surface(string page, float left, bool visible = true) => new()
        {
            PageKey = page, SurfaceId = "shared_card", Left = left, Right = left + 100,
            Top = 40, Bottom = 70, IsVisible = visible, IsScopeActive = visible,
            HasClipRect = true, ClipRight = 100, ClipBottom = 100
        };
        bridge.PublishSnapshots([Surface("Catalog:Modpacks", 0), Surface("Catalog:Mods", 100, false)]);
        handler.SyncSurfacesFromBridge("Catalog:Modpacks");
        var settled = Assert.Single(handler.VisibleSurfaces);
        ParticleOverlayControl.ParticleVisualHandler.EnsureHeightsAllocated(settled);
        settled.Heights![8] = 3f; settled.MaxHeight = 3f;
        bridge.PublishSnapshots([Surface("Catalog:Modpacks", -40), Surface("Catalog:Mods", 60), Surface("Profiles", 0)]);
        handler.SyncSurfacesFromBridge("Catalog:Mods");
        Assert.Equal(2, handler.VisibleSurfaces.Count);
        Assert.Same(settled, handler.VisibleSurfaces.Single(s => s.PageKey == "Catalog:Modpacks"));
        Assert.Equal(-40f, settled.Left); Assert.Equal(3f, settled.Heights[8]); Assert.Equal(1f, settled.FadeOpacity);
        var incoming = handler.VisibleSurfaces.Single(s => s.PageKey == "Catalog:Mods");
        bridge.PublishSnapshots([Surface("Catalog:Modpacks", -15), Surface("Catalog:Mods", 85)]);
        handler.SyncSurfacesFromBridge("Catalog:Modpacks");
        Assert.Contains(incoming, handler.VisibleSurfaces);
        Assert.Equal(-15f, settled.Left); Assert.Equal(1f, settled.FadeOpacity);
        bridge.PublishSnapshots([Surface("Catalog:Modpacks", 0), Surface("Catalog:Mods", 100, false)]);
        handler.SyncSurfacesFromBridge("Catalog:Modpacks");
        Assert.Same(settled, Assert.Single(handler.VisibleSurfaces));
        Assert.Equal(0f, settled.Left); Assert.Equal(3f, settled.Heights[8]); Assert.Equal(1f, settled.FadeOpacity);
        bridge.PublishSnapshots([Surface("Catalog:Modpacks", 0), Surface("Profiles", 0)]);
        handler.SyncSurfacesFromBridge("Profiles");
        Assert.Equal("Profiles", Assert.Single(handler.VisibleSurfaces).PageKey);
    }

    [AvaloniaFact]
    public void SnowViewportClip_IsFixedDuringMotionAndAfterReachingZero()
    {
        var card = new Border { Width = 100, Height = 40 };
        SnowCollider.SetIsEnabled(card, true);
        SnowCollider.SetSurfaceId(card, "snow-seam");
        SnowCollider.SetPageKey(card, "Catalog:Mods");
        var page = new Panel { Children = { card } };
        var viewport = new Panel { ClipToBounds = true, Children = { page } };
        viewport.Classes.Add("swipeViewport");
        var win = new Window { Content = viewport, Width = 500, Height = 260 };
        var snapshots = new List<ColliderSnapshot>();
        bool active = SnowColliderRegistry.IsCollectionActive;
        try
        {
            SnowColliderRegistry.IsCollectionActive = true;
            win.Show();
            Dispatcher.UIThread.RunJobs();
            page.RenderTransform = new TranslateTransform(200, 0);
            SnowColliderRegistry.CollectSnapshots(viewport, snapshots);
            var moving = Assert.Single(snapshots, s => s.SurfaceId == "snow-seam");
            Assert.True(moving.HasClipRect);
            page.RenderTransform = new TranslateTransform(0, 0);
            SnowColliderRegistry.CollectSnapshots(viewport, snapshots);
            var rest = Assert.Single(snapshots, s => s.SurfaceId == "snow-seam");
            Assert.Equal(200f, moving.Left - rest.Left, 2);
            Assert.True(rest.HasClipRect);
            Assert.Equal(moving.ClipLeft, rest.ClipLeft);
            Assert.Equal(moving.ClipRight, rest.ClipRight);
            Assert.Equal(moving.ClipTop, rest.ClipTop);
            Assert.Equal(moving.ClipBottom, rest.ClipBottom);
        }
        finally
        {
            win.Close();
            SnowColliderRegistry.IsCollectionActive = active;
        }
    }

    [Fact]
    public void PopulatedSnowSurfaces_ReplayShrinkingAndGrowingSnapshotsWithoutPoisoningBuffers()
    {
        var bridge = new ParticleOverlayControl.SharedPhysicsBridge();
        var handler = new ParticleOverlayControl.ParticleVisualHandler(bridge);
        static PluginColliderSnapshot Surface(float width, float x) => new()
        {
            PageKey = "Catalog:Mods", SurfaceId = "resized_live_card", Left = x,
            Right = x + width, Top = 50, Bottom = 90, IsVisible = true, IsScopeActive = true,
            HasClipRect = true, ClipRight = 1280, ClipBottom = 700
        };
        bridge.PublishSnapshots([Surface(1200, 0)]);
        handler.SyncSurfacesFromBridge("Catalog:Mods");
        var settled = Assert.Single(handler.VisibleSurfaces);
        settled.Heights = Enumerable.Range(0, settled.CellCount)
            .Select(i => 1f + (i % 7) * .35f).ToArray();
        ParticleOverlayControl.ParticleVisualHandler.RecomputeMaxHeight(settled);
        float mean = settled.Heights.Average();
        using var ridge = new ParticleOverlayControl.ParticleVisualHandler.RidgeGeometry();
        var store = new Dictionary<string, Dictionary<string, ParticleOverlayControl.DriftSurface>>
            { ["Catalog:Mods"] = new() { ["resized_live_card"] = settled } };
        // The prior implementation failed on the very first populated shrink,
        // then every subsequent snapshot indexed the already shortened buffer.
        for (int i = 0; i < 80; i++)
        {
            float width = (i % 4) switch { 0 => 88, 1 => 1200, 2 => 517, _ => 205 };
            bridge.PublishSnapshots([Surface(width, (i % 20) * 21f)]);
            handler.SyncSurfacesFromBridge("Catalog:Mods");
            Assert.Same(settled, Assert.Single(handler.VisibleSurfaces));
            Assert.Equal(settled.CellCount, settled.Heights.Length);
            Assert.Equal(settled.CellCount, settled.HeightCaps!.Length);
            Assert.Equal(settled.Heights.Max(), settled.MaxHeight);
            Assert.Equal(mean, settled.Heights.Average(), 3);
            ridge.Update(settled);
            Assert.NotEmpty(ridge.Runs);
            var saved = new WeatherAccumulationData();
            ParticleOverlayControl.ParticleVisualHandler.PackFloatStoreIntoMode(saved, "Snow", store);
            float[] packed = saved.FloatModes["Snow"]["Catalog:Mods"]["resized_live_card"];
            Assert.Equal(settled.CellCount, packed.Length);
        }
    }

    [Fact]
    public void InterruptedResize_MismatchedMetadataRecoversFromActualHeightsWithoutErasingSnow()
    {
        var surface = SnowEdge(30, 11);
        // Simulate the damaged state from the original exception: count still
        // describes the old 100-cell surface, while the buffer has only five.
        surface.CellCount = 100;
        surface.Width = 400;
        surface.Right = 400;
        surface.Heights = [1, 2, 7, 2, 1];
        ParticleOverlayControl.ParticleVisualHandler.RecomputeMaxHeight(surface);
        Assert.Equal(7f, surface.MaxHeight);
        var store = new Dictionary<string, Dictionary<string, ParticleOverlayControl.DriftSurface>>
            { ["Catalog:Mods"] = new() { ["old_card"] = surface } };
        var saved = new WeatherAccumulationData();
        ParticleOverlayControl.ParticleVisualHandler.PackFloatStoreIntoMode(saved, "Snow", store);
        Assert.Equal(surface.Heights, saved.FloatModes["Snow"]["Catalog:Mods"]["old_card"]);
        using var ridge = new ParticleOverlayControl.ParticleVisualHandler.RidgeGeometry();
        ridge.Update(surface); // consumers defensively use actual buffer length
        ParticleOverlayControl.ParticleVisualHandler.EnsureSurfaceWidth(surface, 400);
        Assert.Equal(100, surface.CellCount);
        Assert.Equal(100, surface.Heights.Length);
        Assert.Equal(100, surface.HeightCaps!.Length);
        Assert.Equal(2.6f, surface.Heights.Average(), 3);
        ridge.Update(surface);
        surface.Heights = [3f, 6f, 9f];
        ParticleOverlayControl.ParticleVisualHandler.EnsureHeightsAllocated(surface);
        Assert.Equal(100, surface.Heights.Length);
        Assert.Equal(6f, surface.Heights.Average(), 3);
    }

    [Fact]
    public void SnowRidgeCache_OnlyRebuildsForShapeNotTravelOrFade()
    {
        using var geometry = new ParticleOverlayControl.ParticleVisualHandler.RidgeGeometry();
        var surface = SnowEdge(20, 51);
        surface.Heights = Enumerable.Repeat(4f, surface.CellCount).ToArray();
        geometry.Update(surface);
        var cached = Assert.Single(geometry.Runs);
        var before = cached.Outer.Bounds;
        Assert.Equal(1, geometry.BuildCount);
        for (int frame = 0; frame < 240; frame++)
        {
            surface.Left = frame * 1.3f;
            surface.Right = surface.Left + 100f;
            surface.Top = frame * 0.4f;
            surface.FadeOpacity = (frame % 10) / 10f;
            geometry.Update(surface);
        }
        Assert.Same(cached, Assert.Single(geometry.Runs));
        Assert.Equal(before, cached.Outer.Bounds);
        Assert.Equal(1, geometry.BuildCount);

        surface.Heights[8] = 7f; // new deposit
        geometry.Update(surface);
        Assert.Equal(2, geometry.BuildCount);
        Assert.True(cached.Outer.Bounds.Top < before.Top);
        Array.Clear(surface.Heights); // brush/deactivation
        geometry.Update(surface);
        Assert.Equal(3, geometry.BuildCount);
        Assert.Empty(geometry.Runs);

        surface.Heights[3] = surface.Heights[4] = 2f;
        geometry.Update(surface);
        Assert.Single(geometry.Runs);
        surface.Right += 8f;
        geometry.Update(surface);
        Assert.Equal(5, geometry.BuildCount);
        surface.CornerRadiusLeft = 12f;
        geometry.Update(surface);
        Assert.Equal(6, geometry.BuildCount);
    }

    [Fact]
    public void EvenSettling_SharesFiveReachableEdgesWithoutTopBiasOrFrameRerolls()
    {
        var edges = Enumerable.Range(0, 5).Select(i => SnowEdge(20 + i * 30, 17 + i)).ToList();
        var counts = new int[edges.Count];
        for (uint seed = 1; seed <= 4096; seed++)
        {
            var target = ParticleOverlayControl.ParticleVisualHandler.ChooseLandingTarget(edges[0], edges, 30, 200, seed, null);
            counts[edges.IndexOf(target)]++;
            foreach (var edge in edges.TakeWhile(e => e.Top <= target.Top))
                Assert.Same(target, ParticleOverlayControl.ParticleVisualHandler.ChooseLandingTarget(edge, edges, 30, 200, seed, target));
        }
        Assert.All(counts, count => Assert.InRange(count, 730, 910));
    }

    [Fact]
    public void EvenSettling_RoundTripsOnAndOffThroughPluginHostWithoutChangingOtherSettings()
    {
        using var scope = new TempAppDataScope();
        var host = PluginTestHelpers.CreateTestHost(new InstanceService(), new FakeAccountService());
        const string id = "background-particles";
        var cfg = new ParticleSettings { Count = 71, Wind = -.4, SnowEvenSettlingEnabled = true };
        cfg.Save(host, id);
        var restored = ParticleSettings.LoadOrMigrate(host, id);
        Assert.True(restored.SnowEvenSettlingEnabled);
        Assert.Equal(71, restored.Count);
        restored.SnowEvenSettlingEnabled = false;
        restored.Save(host, id);
        var off = ParticleSettings.LoadOrMigrate(host, id);
        Assert.False(off.SnowEvenSettlingEnabled);
        Assert.Equal(-.4, off.Wind);
    }

    [Fact]
    public void EvenSettling_RecoversWhenTargetLeavesAndDoesNotPassLastReachableEdge()
    {
        Assert.False(new ParticleSettings().SnowEvenSettlingEnabled);
        var top = SnowEdge(20, 5);
        var hidden = SnowEdge(60, 9); hidden.IsVisibleInFrame = false;
        var clipped = SnowEdge(80, 13); clipped.HasClipRect = true; clipped.ClipTop = 95; clipped.ClipBottom = 200; clipped.ClipRight = 100;
        var beside = SnowEdge(100, 17); beside.Left = 60;
        var offscreen = SnowEdge(300, 21);
        var surfaces = new List<ParticleOverlayControl.DriftSurface> { top, hidden, clipped, beside, offscreen };
        for (uint seed = 0; seed < 1024; seed++)
            Assert.Same(top, ParticleOverlayControl.ParticleVisualHandler.ChooseLandingTarget(top, surfaces, 30, 200, seed, hidden));
    }

    private static ParticleOverlayControl.DriftSurface SnowEdge(float y, int id) => new()
    { SurfaceIdHash = id, IsVisibleInFrame = true, CellCount = 25, Left = 0, Right = 100, Top = y, Bottom = y + 16 };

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
