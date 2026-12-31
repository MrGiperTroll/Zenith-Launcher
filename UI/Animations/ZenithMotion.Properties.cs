using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ZenithLauncher.Models;

namespace ZenithLauncher.UI.Animations;

public enum MotionCategory
{
    Auto,
    PageAndCatalog,
    InternalTabs,
    Modals,
    Sidebars,
    Popups,
    Startup,
    Catalog,
    DetailEffects,
    Dropdowns
}

/// <summary>
/// High-fluidity UI motion engine combining render-thread Avalonia Composition API
/// spatial animations (Translation / Scale around layout CenterPoint) with synchronized
/// VSync opacity envelopes so CompositingRenderer property syncs never cancel fades.
/// Supports granular category toggles and independent smooth scrolling.
/// </summary>
public static partial class ZenithMotion
{
    public const string MotionCtrlBgTransitionsKey = "MotionCtrlBgTransitions";
    public const string MotionCtrlBgFgTransitionsKey = "MotionCtrlBgFgTransitions";
    public const string MotionCtrlBgBorderTransitionsKey = "MotionCtrlBgBorderTransitions";
    public const string MotionBorderBgTransitionsKey = "MotionBorderBgTransitions";
    public const string MotionBorderBgBorderTransitionsKey = "MotionBorderBgBorderTransitions";
    public const string MotionPresenterBgTransitionsKey = "MotionPresenterBgTransitions";
    public const string MotionScrollbarTransitionsKey = "MotionScrollbarTransitions";

    public static readonly AttachedProperty<bool> ModalOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ModalOpen", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> SlidePanelOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("SlidePanelOpen", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> ToastOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ToastOpen", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> RevealOnAttachProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("RevealOnAttach", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> DropdownPopupMotionProperty =
        AvaloniaProperty.RegisterAttached<Popup, bool>("DropdownPopupMotion", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> SubmenuPopupMotionProperty =
        AvaloniaProperty.RegisterAttached<Popup, bool>("SubmenuPopupMotion", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> SubmenuPanelOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("SubmenuPanelOpen", typeof(ZenithMotion));

    public static readonly AttachedProperty<bool> ExpandOpenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ExpandOpen", typeof(ZenithMotion), defaultValue: true);

    public static readonly AttachedProperty<bool> ChevronExpandedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("ChevronExpanded", typeof(ZenithMotion), defaultValue: false);

    public static readonly AttachedProperty<double> ChevronExpandedAngleProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("ChevronExpandedAngle", typeof(ZenithMotion), defaultValue: 180.0);

    public static readonly AttachedProperty<string?> TabSwitchKeyProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("TabSwitchKey", typeof(ZenithMotion), defaultValue: null);

    public static readonly AttachedProperty<MotionCategory> CategoryProperty =
        AvaloniaProperty.RegisterAttached<Control, MotionCategory>("Category", typeof(ZenithMotion), MotionCategory.Auto);

    // Expressive Apple/Android curves: silky velocity across full 240-320ms travel, zero jitter.
    private static readonly SplineEasing FluidEnter = new(0.22, 1.0, 0.36, 1.0);
    private static readonly SplineEasing SpatialGlide = new(0.16, 1.0, 0.3, 1.0);
    private static readonly SplineEasing SoftTabCurve = new(0.24, 1.0, 0.42, 1.0);
    private static readonly SplineEasing SilkFade = new(0.25, 0.92, 0.38, 1.0);
    private static readonly SplineEasing SoftTabFade = new(0.28, 0.92, 0.42, 1.0);
    private static readonly SplineEasing ExitAccelerate = new(0.4, 0.0, 0.8, 0.25);

    private static readonly Vector3D ZeroTranslation = default;
    private static readonly Vector3D UnitScale = new(1.0, 1.0, 1.0);

    private static readonly Transitions EmptyTransitions = new();

    private sealed class MotionTrack
    {
        public uint Generation;
        public uint OpacityGeneration;
        public MotionCategory Category = MotionCategory.Auto;
        public bool ControlsVisibility;
        public bool HasInitializedOpen;
        public bool IsOpen;
        public bool DropdownOpen;
        public bool IsAnimating;
        public bool IsOpacityAnimating;
        public long StartTicks;
        public long OpacityStartTicks;
        public double DurationMs;
        public double OpacityDurationMs;
        public Vector3D FromTranslation;
        public Vector3D ToTranslation;
        public Vector3D FromScale = UnitScale;
        public Vector3D ToScale = UnitScale;
        public double FromOpacity = 1.0;
        public double ToOpacity = 1.0;
        public Func<double, double> SpatialCurve = Linear;
        public Func<double, double> OpacityCurve = Linear;
        public Action? CleanupPending;
        public Control? SecondaryTarget;
        public bool IsExpandTrack;
        public bool IsExpandAnimating;
        public uint ExpandGen;
        public double CurrentExpandHeight = double.NaN;
        public bool IsChevronTrack;
        public bool HasInitializedChevron;
        public bool IsChevronExpanded;
        public uint ChevronGen;
        public bool IsTabSwitchTrack;
        public bool HasInitializedTabSwitch;
        public string? LastTabSwitchKey;
        public uint TabSwitchGen;
        public bool IsTabSwitchAnimating;
    }

    private static readonly ConditionalWeakTable<Control, MotionTrack> Tracks = new();
    private static readonly List<WeakReference<Control>> ActiveControls = new();

    private static bool _isEnabled = true;
    private static bool _pageTransitionsEnabled = true;
    private static bool _tabTransitionsEnabled = true;
    private static bool _modalsEnabled = true;
    private static bool _sidebarsEnabled = true;
    private static bool _popupsEnabled;
    private static bool _dropdownsEnabled = true;
    private static bool _catalogEnabled = true;
    private static bool _detailEffectsEnabled;
    private static bool _systemMotionAllowed = true;
    private static MotionTuning _tuning = MotionTuning.Default;
    private static bool _startupEnabled = true;
    private static bool _smoothScrollEnabled = true;

    public static bool IsEnabled => _isEnabled && _systemMotionAllowed;
    public static bool IsSystemMotionAllowed => _systemMotionAllowed;
    public static MotionTuning CurrentTuning => _tuning;
    public static bool IsSmoothScrollEnabled => _smoothScrollEnabled && IsEnabled;
    public static event Action<bool>? EnabledChanged;
    public static event Action<bool>? SmoothScrollEnabledChanged;
    public static event Action? MotionConfigChanged;

    static ZenithMotion()
    {
        ModalOpenProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleModalOpenChanged(ctrl, e.GetNewValue<bool>()));
        SlidePanelOpenProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            AnimateSlidePanel(ctrl, e.GetNewValue<bool>()));
        ToastOpenProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleToastOpenChanged(ctrl, e.GetNewValue<bool>()));
        RevealOnAttachProperty.Changed.AddClassHandler<Control>(OnRevealOnAttachChanged);
        SubmenuPopupMotionProperty.Changed.AddClassHandler<Popup>(OnSubmenuPopupMotionChanged);
        DropdownPopupMotionProperty.Changed.AddClassHandler<Popup>(OnDropdownPopupMotionChanged);
        SubmenuPanelOpenProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleSubmenuPanelOpenChanged(ctrl, e.GetNewValue<bool>()));
        ExpandOpenProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleExpandOpenChanged(ctrl, e.GetNewValue<bool>()));
        ChevronExpandedProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleChevronExpandedChanged(ctrl, e.GetNewValue<bool>()));
        ChevronExpandedAngleProperty.Changed.AddClassHandler<Control>((ctrl, _) =>
            RefreshChevronTargetAngle(ctrl));
        TabSwitchKeyProperty.Changed.AddClassHandler<Control>((ctrl, e) =>
            HandleTabSwitchKeyChanged(ctrl, e.GetNewValue<string?>()));
    }

    public static bool GetModalOpen(Control control) => control.GetValue(ModalOpenProperty);
    public static void SetModalOpen(Control control, bool value) => control.SetValue(ModalOpenProperty, value);

    public static bool GetSlidePanelOpen(Control control) => control.GetValue(SlidePanelOpenProperty);
    public static void SetSlidePanelOpen(Control control, bool value) =>
        control.SetValue(SlidePanelOpenProperty, value);

    public static bool GetToastOpen(Control control) => control.GetValue(ToastOpenProperty);
    public static void SetToastOpen(Control control, bool value) =>
        control.SetValue(ToastOpenProperty, value);

    public static bool GetRevealOnAttach(Control control) => control.GetValue(RevealOnAttachProperty);
    public static void SetRevealOnAttach(Control control, bool value) =>
        control.SetValue(RevealOnAttachProperty, value);

    public static bool GetDropdownPopupMotion(Popup popup) => popup.GetValue(DropdownPopupMotionProperty);
    public static void SetDropdownPopupMotion(Popup popup, bool value) =>
        popup.SetValue(DropdownPopupMotionProperty, value);

    public static bool GetSubmenuPopupMotion(Popup popup) => popup.GetValue(SubmenuPopupMotionProperty);
    public static void SetSubmenuPopupMotion(Popup popup, bool value) =>
        popup.SetValue(SubmenuPopupMotionProperty, value);

    public static bool GetSubmenuPanelOpen(Control control) => control.GetValue(SubmenuPanelOpenProperty);
    public static void SetSubmenuPanelOpen(Control control, bool value) =>
        control.SetValue(SubmenuPanelOpenProperty, value);

    public static bool GetExpandOpen(Control control) => control.GetValue(ExpandOpenProperty);
    public static void SetExpandOpen(Control control, bool value) =>
        control.SetValue(ExpandOpenProperty, value);

    public static bool GetChevronExpanded(Control control) => control.GetValue(ChevronExpandedProperty);
    public static void SetChevronExpanded(Control control, bool value) =>
        control.SetValue(ChevronExpandedProperty, value);

    public static double GetChevronExpandedAngle(Control control) => control.GetValue(ChevronExpandedAngleProperty);
    public static void SetChevronExpandedAngle(Control control, double value) =>
        control.SetValue(ChevronExpandedAngleProperty, value);

    public static string? GetTabSwitchKey(Control control) => control.GetValue(TabSwitchKeyProperty);
    public static void SetTabSwitchKey(Control control, string? value) =>
        control.SetValue(TabSwitchKeyProperty, value);

    public static MotionCategory GetCategory(Control control) => control.GetValue(CategoryProperty);
    public static void SetCategory(Control control, MotionCategory value) =>
        control.SetValue(CategoryProperty, value);

    public static bool IsCategoryEnabled(MotionCategory category) => category switch
    {
        MotionCategory.PageAndCatalog => IsEnabled && _pageTransitionsEnabled,
        MotionCategory.Catalog => IsEnabled && _catalogEnabled,
        MotionCategory.DetailEffects => IsEnabled && _detailEffectsEnabled,
        MotionCategory.InternalTabs => IsEnabled && _tabTransitionsEnabled,
        MotionCategory.Modals => IsEnabled && _modalsEnabled,
        MotionCategory.Sidebars => IsEnabled && _sidebarsEnabled,
        MotionCategory.Startup => IsEnabled && _startupEnabled,
        MotionCategory.Popups => IsEnabled && _popupsEnabled,
        MotionCategory.Dropdowns => IsEnabled && _dropdownsEnabled,
        _ => IsEnabled
    };

    private static MotionCategory ResolveCategory(Control control, MotionCategory defaultCategory)
    {
        var explicitCat = control.GetValue(CategoryProperty);
        return explicitCat == MotionCategory.Auto ? defaultCategory : explicitCat;
    }

    private static Transitions CreateCtrlBgTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = TemplatedControl.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };

    private static Transitions CreateCtrlBgFgTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = TemplatedControl.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        },
        new BrushTransition
        {
            Property = TemplatedControl.ForegroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };

    private static Transitions CreateCtrlBgBorderTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = TemplatedControl.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        },
        new BrushTransition
        {
            Property = TemplatedControl.BorderBrushProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };

    private static Transitions CreateBorderBgTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = Border.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };

    private static Transitions CreateBorderBgBorderTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = Border.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        },
        new BrushTransition
        {
            Property = Border.BorderBrushProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };

    private static Transitions CreatePresenterBgTransitions(int milliseconds = 150) => new()
    {
        new BrushTransition
        {
            Property = ContentPresenter.BackgroundProperty,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new SplineEasing(0.16, 1.0, 0.3, 1.0)
        }
    };
}
