using Avalonia.Controls;
using Kable.UI.Avalonia.ViewModels;

namespace Kable.UI.Avalonia;

public partial class CommTerminalView : UserControl
{
    public CommTerminalView()
    {
        InitializeComponent();
    }

    public CommTerminalView(CommTerminalViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }
}
