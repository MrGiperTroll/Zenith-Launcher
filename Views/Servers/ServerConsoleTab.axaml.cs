using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ZenithLauncher.ViewModels;

namespace ZenithLauncher.Views.Servers;

public partial class ServerConsoleTab : UserControl
{
    private CreateServerViewModel? _subscribedVm;

    public ServerConsoleTab()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => ResubscribeConsole();
        ResubscribeConsole();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_subscribedVm != null)
        {
            _subscribedVm.ConsoleUpdated -= OnConsoleUpdated;
            _subscribedVm = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResubscribeConsole();
    }

    private void ResubscribeConsole()
    {
        if (_subscribedVm != null)
            _subscribedVm.ConsoleUpdated -= OnConsoleUpdated;
        _subscribedVm = DataContext as CreateServerViewModel;
        if (_subscribedVm != null)
            _subscribedVm.ConsoleUpdated += OnConsoleUpdated;
    }

    private void OnConsoleUpdated()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var box = this.FindControl<TextBox>("ConsoleBox");
            if (box != null)
                box.CaretIndex = box.Text?.Length ?? 0;
        }, DispatcherPriority.Background);
    }

    private void OnConsoleInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (sender is TextBox tb)
                {
                    var caret = tb.CaretIndex;
                    var text = tb.Text ?? "";
                    tb.Text = text.Insert(caret, "\n");
                    tb.CaretIndex = caret + 1;
                    e.Handled = true;
                }
            }
            else
            {
                if (DataContext is CreateServerViewModel vm)
                {
                    vm.SendConsoleCommand();
                    e.Handled = true;
                }
            }
        }
    }
}
