using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kable.UI.Wpf.Controls;

public partial class MemoryFieldCardControl : UserControl
{
    public static readonly DependencyProperty OffsetTextProperty = DependencyProperty.Register(
        nameof(OffsetText), typeof(string), typeof(MemoryFieldCardControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty FieldNameProperty = DependencyProperty.Register(
        nameof(FieldName), typeof(string), typeof(MemoryFieldCardControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TagTextProperty = DependencyProperty.Register(
        nameof(TagText), typeof(string), typeof(MemoryFieldCardControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TagBackgroundProperty = DependencyProperty.Register(
        nameof(TagBackground), typeof(Brush), typeof(MemoryFieldCardControl), new PropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty TagForegroundProperty = DependencyProperty.Register(
        nameof(TagForeground), typeof(Brush), typeof(MemoryFieldCardControl), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty TagFontWeightProperty = DependencyProperty.Register(
        nameof(TagFontWeight), typeof(FontWeight), typeof(MemoryFieldCardControl),
        new PropertyMetadata(FontWeights.SemiBold));

    public static readonly DependencyProperty CardMarginProperty = DependencyProperty.Register(
        nameof(CardMargin), typeof(Thickness), typeof(MemoryFieldCardControl),
        new PropertyMetadata(new Thickness(0, 0, 0, 6)));

    public MemoryFieldCardControl()
    {
        InitializeComponent();
    }

    public string OffsetText
    {
        get => (string)GetValue(OffsetTextProperty);
        set => SetValue(OffsetTextProperty, value);
    }

    public string FieldName
    {
        get => (string)GetValue(FieldNameProperty);
        set => SetValue(FieldNameProperty, value);
    }

    public string TagText
    {
        get => (string)GetValue(TagTextProperty);
        set => SetValue(TagTextProperty, value);
    }

    public Brush TagBackground
    {
        get => (Brush)GetValue(TagBackgroundProperty);
        set => SetValue(TagBackgroundProperty, value);
    }

    public Brush TagForeground
    {
        get => (Brush)GetValue(TagForegroundProperty);
        set => SetValue(TagForegroundProperty, value);
    }

    public FontWeight TagFontWeight
    {
        get => (FontWeight)GetValue(TagFontWeightProperty);
        set => SetValue(TagFontWeightProperty, value);
    }

    public Thickness CardMargin
    {
        get => (Thickness)GetValue(CardMarginProperty);
        set => SetValue(CardMarginProperty, value);
    }
}
