using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kable.UI.Wpf.Controls;

public partial class FilterToolbarControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(FilterToolbarControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TitleForegroundProperty = DependencyProperty.Register(
        nameof(TitleForeground), typeof(Brush), typeof(FilterToolbarControl), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty TitleFontSizeProperty = DependencyProperty.Register(
        nameof(TitleFontSize), typeof(double), typeof(FilterToolbarControl), new PropertyMetadata(14.0));

    public static readonly DependencyProperty FilterTextProperty = DependencyProperty.Register(
        nameof(FilterText), typeof(string), typeof(FilterToolbarControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty FilterWidthProperty = DependencyProperty.Register(
        nameof(FilterWidth), typeof(double), typeof(FilterToolbarControl), new PropertyMetadata(180.0));

    public static readonly DependencyProperty ToolbarPaddingProperty = DependencyProperty.Register(
        nameof(ToolbarPadding), typeof(Thickness), typeof(FilterToolbarControl),
        new PropertyMetadata(new Thickness(12, 10, 12, 10)));

    public static readonly DependencyProperty LeftContentProperty = DependencyProperty.Register(
        nameof(LeftContent), typeof(object), typeof(FilterToolbarControl), new PropertyMetadata(null));

    public FilterToolbarControl()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public Brush TitleForeground
    {
        get => (Brush)GetValue(TitleForegroundProperty);
        set => SetValue(TitleForegroundProperty, value);
    }

    public double TitleFontSize
    {
        get => (double)GetValue(TitleFontSizeProperty);
        set => SetValue(TitleFontSizeProperty, value);
    }

    public string FilterText
    {
        get => (string)GetValue(FilterTextProperty);
        set => SetValue(FilterTextProperty, value);
    }

    public double FilterWidth
    {
        get => (double)GetValue(FilterWidthProperty);
        set => SetValue(FilterWidthProperty, value);
    }

    public Thickness ToolbarPadding
    {
        get => (Thickness)GetValue(ToolbarPaddingProperty);
        set => SetValue(ToolbarPaddingProperty, value);
    }

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }
}
