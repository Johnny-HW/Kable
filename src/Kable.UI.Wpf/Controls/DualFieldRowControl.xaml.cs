using System.Windows;
using System.Windows.Controls;

namespace Kable.UI.Wpf.Controls;

public partial class DualFieldRowControl : UserControl
{
    public static readonly DependencyProperty LeftLabelProperty = DependencyProperty.Register(
        nameof(LeftLabel), typeof(string), typeof(DualFieldRowControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LeftTextProperty = DependencyProperty.Register(
        nameof(LeftText), typeof(string), typeof(DualFieldRowControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty RightLabelProperty = DependencyProperty.Register(
        nameof(RightLabel), typeof(string), typeof(DualFieldRowControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RightTextProperty = DependencyProperty.Register(
        nameof(RightText), typeof(string), typeof(DualFieldRowControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty RowMarginProperty = DependencyProperty.Register(
        nameof(RowMargin), typeof(Thickness), typeof(DualFieldRowControl), new PropertyMetadata(new Thickness(0)));

    public DualFieldRowControl()
    {
        InitializeComponent();
    }

    public string LeftLabel
    {
        get => (string)GetValue(LeftLabelProperty);
        set => SetValue(LeftLabelProperty, value);
    }

    public string LeftText
    {
        get => (string)GetValue(LeftTextProperty);
        set => SetValue(LeftTextProperty, value);
    }

    public string RightLabel
    {
        get => (string)GetValue(RightLabelProperty);
        set => SetValue(RightLabelProperty, value);
    }

    public string RightText
    {
        get => (string)GetValue(RightTextProperty);
        set => SetValue(RightTextProperty, value);
    }

    public Thickness RowMargin
    {
        get => (Thickness)GetValue(RowMarginProperty);
        set => SetValue(RowMarginProperty, value);
    }
}
