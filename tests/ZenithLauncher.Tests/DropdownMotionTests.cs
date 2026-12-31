using System.Text.Json;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ZenithLauncher.Models;
using ZenithLauncher.UI.Animations;
using ZenithLauncher.UI.Theming;

namespace ZenithLauncher.Tests;

public class DropdownMotionTests
{
    [Fact]
    public void DropdownsDefaultOnButLegacyExplicitPopupChoiceAndNewChoiceSurvive()
    {
        var fresh = new LauncherConfigData();
        Assert.True(fresh.UiAnimDropdownsEnabled ?? true);
        Assert.False(fresh.UiAnimPopupsEnabled);

        static LauncherConfigData Load(string json) =>
            JsonSerializer.Deserialize(json, LauncherJsonContext.Default.LauncherConfigData)!;

        Assert.True(Load("{}").UiAnimDropdownsEnabled);
        Assert.True(Load("""{"UiAnimPopupsEnabled":true}""").UiAnimDropdownsEnabled);
        Assert.False(Load("""{"UiAnimPopupsEnabled":false}""").UiAnimDropdownsEnabled);
        Assert.True(Load("""{"UiAnimPopupsEnabled":false,"UiAnimDropdownsEnabled":true}""").UiAnimDropdownsEnabled);
        Assert.False(Load("""{"UiAnimPopupsEnabled":true,"UiAnimDropdownsEnabled":false}""").UiAnimDropdownsEnabled);
        var roundTrip = Load(JsonSerializer.Serialize(new LauncherConfigData
        {
            UiAnimDropdownsEnabled = false,
            UiAnimPopupsEnabled = true
        }, LauncherJsonContext.Default.LauncherConfigData));
        Assert.False(roundTrip.UiAnimDropdownsEnabled);
        Assert.True(roundTrip.UiAnimPopupsEnabled);
    }

    [AvaloniaFact]
    public void RealFlyoutAndNativeComboBoxUseSeparateDropdownMotionAndResetImmediately()
    {
        var choice = new Button { Content = "Choice" };
        var flyout = new Flyout { Content = choice };
        var trigger = new Button { Content = "Profiles", Flyout = flyout };
        var combo = new ComboBox { ItemsSource = new[] { "Vanilla", "Fabric" }, SelectedIndex = 0 };
        var panel = new StackPanel { Children = { trigger, combo } };
        var window = new Window { Content = panel, Width = 420, Height = 280 };

        static void Configure(bool dropdowns, bool popups = false, bool master = true) =>
            ZenithMotion.Configure(master, true, true, true, true, popups, true, true,
                catalog: true, detailEffects: false, tuning: new MotionTuning { FeedbackSpeed = 70 },
                dropdowns: dropdowns);
        static Control Presenter(Control content) => content.GetVisualAncestors().OfType<Control>()
            .First(c => c.GetType().Name == "FlyoutPresenter");

        try
        {
            ZenithMotion.SetSystemMotionAllowed(true);
            Configure(true);
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.Dropdowns));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Popups));
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.DetailEffects));
            window.Show();
            Dispatcher.UIThread.RunJobs();

            flyout.ShowAt(trigger);
            Dispatcher.UIThread.RunJobs();
            var presenter = Presenter(choice);
            Assert.True(ZenithMotion.GetRevealOnAttach(presenter));
            Assert.True(flyout.IsOpen);
            Assert.True(choice.IsHitTestVisible && choice.IsEffectivelyEnabled);
            Assert.InRange(presenter.Opacity, 0.25, 0.999);
            Configure(false, popups: true);
            Assert.Equal(1, presenter.Opacity);
            Assert.True(flyout.IsOpen);
            Assert.True(ZenithMotion.IsCategoryEnabled(MotionCategory.Popups));
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();

            Configure(true);
            combo.ApplyTemplate();
            var popup = TemplateExtensions.GetTemplateDescendants(combo).OfType<Popup>()
                .Single(p => p.Name == "PART_Popup");
            Assert.True(ZenithMotion.GetDropdownPopupMotion(popup));
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            var child = Assert.IsAssignableFrom<Control>(popup.Child);
            Assert.True(popup.IsOpen);
            Assert.True(child.IsHitTestVisible);
            Assert.InRange(child.Opacity, 0.25, 0.999);
            combo.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, child.Opacity);

            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            ZenithMotion.SetSystemMotionAllowed(false);
            Assert.False(ZenithMotion.IsCategoryEnabled(MotionCategory.Dropdowns));
            Assert.Equal(1, child.Opacity);
            Assert.True(popup.IsOpen);
            combo.IsDropDownOpen = false;
            ZenithMotion.SetSystemMotionAllowed(true);
            Configure(true, master: false);
            combo.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, child.Opacity);
            Assert.True(popup.IsOpen);
        }
        finally
        {
            flyout.Hide();
            window.Close();
            ZenithMotion.SetSystemMotionAllowed(true);
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void OpeningFrameStillRevealsAfterMountDelayAndRestoresOnClose()
    {
        var child = new Button { Content = "Option", Classes = { "flyoutOptionBtn" } };
        var trigger = new Button { Content = "Trigger", Flyout = new Flyout { Content = child } };
        var flyout = Assert.IsType<Flyout>(trigger.Flyout);
        var window = new Window { Width = 400, Height = 260, Content = trigger };
        try
        {
            ZenithMotion.SetSystemMotionAllowed(true);
            ZenithMotion.Configure(true, true, true, true, true, false, true,
                catalog: true, detailEffects: false, dropdowns: true);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            flyout.ShowAt(trigger);
            Dispatcher.UIThread.RunJobs();
            var presenter = child.GetVisualAncestors().OfType<Control>()
                .First(c => c.GetType().Name == "FlyoutPresenter");
            var comp = ElementComposition.GetElementVisual(presenter);
            Assert.NotNull(comp);
            Assert.InRange(presenter.Opacity, 0.35, 0.99);
            Assert.InRange(comp!.Translation.Y, -4, -0.001);

            // Simulate a delayed first compositing callback (longer than the
            // entire nominal reveal). The first visible frame must not jump
            // straight to full opacity or consume the spatial movement.
            System.Threading.Thread.Sleep(170);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(presenter.Opacity, 0.35, 0.95);
            Assert.InRange(comp.Translation.Y, -4, -0.001);
            Assert.True(child.IsHitTestVisible);
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, presenter.Opacity);
            Assert.False(flyout.IsOpen);
        }
        finally
        {
            flyout.Hide();
            window.Close();
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }

    [AvaloniaFact]
    public void PressedFlyoutOptionUsesThemeBrushNotPlatformWhite()
    {
        var priorTheme = LauncherConfigData.Load();
        var normal = new Button { Content = "Option", Classes = { "flyoutOptionBtn" } };
        var selected = new Button { Content = "Selected", Classes = { "flyoutOptionBtn", "selected" } };
        var panel = new StackPanel { Children = { normal, selected } };
        var window = new Window { Content = panel, Width = 400, Height = 260 };
        try
        {
            ZenithTheme.Apply(new LauncherConfigData());
            ZenithMotion.Configure(true, true, true, true, true, false, true,
                catalog: true, detailEffects: false, dropdowns: true);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            void CheckPressed(Button button, string brushKey)
            {
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                Assert.True(center.HasValue);
                var point = center!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(":pressed", button.Classes);
                var presenter = TemplateExtensions.GetTemplateDescendants(button).OfType<ContentPresenter>()
                    .Single(c => c.Name == "PART_ContentPresenter");
                Assert.True(Application.Current!.Resources.TryGetValue(brushKey, out var brush));
                var expected = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
                var actual = Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background);
                Assert.Equal(expected.Color, actual.Color);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }

            CheckPressed(normal, "RowHoverBrush");
            CheckPressed(selected, "AccentBrushHover");
        }
        finally
        {
            window.Close();
            ZenithTheme.Apply(priorTheme);
            ZenithMotion.Configure(true, true, true, true, true, true, true);
        }
    }
}