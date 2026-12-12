using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;

namespace Kable.UI.Avalonia.Controls;

public partial class FilterToolbarControl : UserControl
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<FilterToolbarControl, string>(nameof(Title), string.Empty);

    public static readonly StyledProperty<IBrush> TitleForegroundProperty =
        AvaloniaProperty.Register<FilterToolbarControl, IBrush>(nameof(TitleForeground), Brushes.Black);

    public static readonly StyledProperty<double> TitleFontSizeProperty =
        AvaloniaProperty.Register<FilterToolbarControl, double>(nameof(TitleFontSize), 14.0);

    public static readonly StyledProperty<string> FilterTextProperty =
        AvaloniaProperty.Register<FilterToolbarControl, string>(
            nameof(FilterText),
            string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> FilterWidthProperty =
        AvaloniaProperty.Register<FilterToolbarControl, double>(nameof(FilterWidth), 180.0);

    public static readonly StyledProperty<Thickness> ToolbarPaddingProperty =
        AvaloniaProperty.Register<FilterToolbarControl, Thickness>(
            nameof(ToolbarPadding),
            new Thickness(12, 10, 12, 10));

    public static readonly StyledProperty<object?> LeftContentProperty =
        AvaloniaProperty.Register<FilterToolbarControl, object?>(nameof(LeftContent));

    public FilterToolbarControl()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public IBrush TitleForeground
    {
        get => GetValue(TitleForegroundProperty);
        set => SetValue(TitleForegroundProperty, value);
    }

    public double TitleFontSize
    {
        get => GetValue(TitleFontSizeProperty);
        set => SetValue(TitleFontSizeProperty, value);
    }

    public string FilterText
    {
        get => GetValue(FilterTextProperty);
        set => SetValue(FilterTextProperty, value);
    }

    public double FilterWidth
    {
        get => GetValue(FilterWidthProperty);
        set => SetValue(FilterWidthProperty, value);
    }

    public Thickness ToolbarPadding
    {
        get => GetValue(ToolbarPaddingProperty);
        set => SetValue(ToolbarPaddingProperty, value);
    }

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }
}
