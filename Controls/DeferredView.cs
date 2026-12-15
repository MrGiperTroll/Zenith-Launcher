using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace ZenithLauncher.Controls;

/// <summary>Build a view once, keeping its own visibility and exit transitions intact.</summary>
public sealed class DeferredView : Decorator
{
    public static readonly StyledProperty<bool> RequestedProperty =
        AvaloniaProperty.Register<DeferredView, bool>(nameof(Requested));

    public bool Requested
    {
        get => GetValue(RequestedProperty);
        set => SetValue(RequestedProperty, value);
    }

    public IDataTemplate? ViewTemplate { get; set; }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        EnsureChild();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RequestedProperty && IsInitialized) EnsureChild();
    }

    private void EnsureChild()
    {
        if (Requested && Child == null) Child = ViewTemplate?.Build(DataContext);
    }
}
