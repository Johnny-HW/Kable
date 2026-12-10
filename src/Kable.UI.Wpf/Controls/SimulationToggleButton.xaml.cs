using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Kable.UI.Wpf.Controls;

public partial class SimulationToggleButton : UserControl
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(SimulationToggleButton), new PropertyMetadata(null));

    public static readonly DependencyProperty IsRunningProperty = DependencyProperty.Register(
        nameof(IsRunning), typeof(bool), typeof(SimulationToggleButton), new PropertyMetadata(false));

    public static readonly DependencyProperty IdleTextProperty = DependencyProperty.Register(
        nameof(IdleText), typeof(string), typeof(SimulationToggleButton), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RunningTextProperty = DependencyProperty.Register(
        nameof(RunningText), typeof(string), typeof(SimulationToggleButton), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IdleBackgroundProperty = DependencyProperty.Register(
        nameof(IdleBackground), typeof(Brush), typeof(SimulationToggleButton), new PropertyMetadata(Brushes.LightGray));

    public static readonly DependencyProperty IdleForegroundProperty = DependencyProperty.Register(
        nameof(IdleForeground), typeof(Brush), typeof(SimulationToggleButton), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty RunningBackgroundProperty = DependencyProperty.Register(
        nameof(RunningBackground), typeof(Brush), typeof(SimulationToggleButton), new PropertyMetadata(Brushes.Green));

    public static readonly DependencyProperty RunningForegroundProperty = DependencyProperty.Register(
        nameof(RunningForeground), typeof(Brush), typeof(SimulationToggleButton), new PropertyMetadata(Brushes.White));

    public static readonly DependencyProperty ButtonPaddingProperty = DependencyProperty.Register(
        nameof(ButtonPadding), typeof(Thickness), typeof(SimulationToggleButton),
        new PropertyMetadata(new Thickness(12, 6, 12, 6)));

    public static readonly DependencyProperty ButtonFontSizeProperty = DependencyProperty.Register(
        nameof(ButtonFontSize), typeof(double), typeof(SimulationToggleButton), new PropertyMetadata(11.0));

    public SimulationToggleButton()
    {
        InitializeComponent();
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool IsRunning
    {
        get => (bool)GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    public string IdleText
    {
        get => (string)GetValue(IdleTextProperty);
        set => SetValue(IdleTextProperty, value);
    }

    public string RunningText
    {
        get => (string)GetValue(RunningTextProperty);
        set => SetValue(RunningTextProperty, value);
    }

    public Brush IdleBackground
    {
        get => (Brush)GetValue(IdleBackgroundProperty);
        set => SetValue(IdleBackgroundProperty, value);
    }

    public Brush IdleForeground
    {
        get => (Brush)GetValue(IdleForegroundProperty);
        set => SetValue(IdleForegroundProperty, value);
    }

    public Brush RunningBackground
    {
        get => (Brush)GetValue(RunningBackgroundProperty);
        set => SetValue(RunningBackgroundProperty, value);
    }

    public Brush RunningForeground
    {
        get => (Brush)GetValue(RunningForegroundProperty);
        set => SetValue(RunningForegroundProperty, value);
    }

    public Thickness ButtonPadding
    {
        get => (Thickness)GetValue(ButtonPaddingProperty);
        set => SetValue(ButtonPaddingProperty, value);
    }

    public double ButtonFontSize
    {
        get => (double)GetValue(ButtonFontSizeProperty);
        set => SetValue(ButtonFontSizeProperty, value);
    }
}
