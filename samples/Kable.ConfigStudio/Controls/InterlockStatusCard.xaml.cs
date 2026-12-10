using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kable.ConfigStudio.Controls;

public partial class InterlockStatusCard : UserControl
{
    public static readonly DependencyProperty CodeProperty = DependencyProperty.Register(
        nameof(Code), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeBackgroundProperty = DependencyProperty.Register(
        nameof(BadgeBackground), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty BadgeForegroundProperty = DependencyProperty.Register(
        nameof(BadgeForeground), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty ProgressValueProperty = DependencyProperty.Register(
        nameof(ProgressValue), typeof(double), typeof(InterlockStatusCard), new PropertyMetadata(0.0));

    public static readonly DependencyProperty ProgressForegroundProperty = DependencyProperty.Register(
        nameof(ProgressForeground), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.Green));

    public static readonly DependencyProperty FooterLeftTextProperty = DependencyProperty.Register(
        nameof(FooterLeftText), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty FooterLeftForegroundProperty = DependencyProperty.Register(
        nameof(FooterLeftForeground), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty FooterRightTextProperty = DependencyProperty.Register(
        nameof(FooterRightText), typeof(string), typeof(InterlockStatusCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty FooterRightForegroundProperty = DependencyProperty.Register(
        nameof(FooterRightForeground), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.Gray));

    public static readonly DependencyProperty CardBorderBrushProperty = DependencyProperty.Register(
        nameof(CardBorderBrush), typeof(Brush), typeof(InterlockStatusCard), new PropertyMetadata(Brushes.LightGray));

    public static readonly DependencyProperty CardMarginProperty = DependencyProperty.Register(
        nameof(CardMargin), typeof(Thickness), typeof(InterlockStatusCard),
        new PropertyMetadata(new Thickness(3, 0, 3, 0)));

    public InterlockStatusCard()
    {
        InitializeComponent();
    }

    public string Code
    {
        get => (string)GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public Brush BadgeBackground
    {
        get => (Brush)GetValue(BadgeBackgroundProperty);
        set => SetValue(BadgeBackgroundProperty, value);
    }

    public Brush BadgeForeground
    {
        get => (Brush)GetValue(BadgeForegroundProperty);
        set => SetValue(BadgeForegroundProperty, value);
    }

    public double ProgressValue
    {
        get => (double)GetValue(ProgressValueProperty);
        set => SetValue(ProgressValueProperty, value);
    }

    public Brush ProgressForeground
    {
        get => (Brush)GetValue(ProgressForegroundProperty);
        set => SetValue(ProgressForegroundProperty, value);
    }

    public string FooterLeftText
    {
        get => (string)GetValue(FooterLeftTextProperty);
        set => SetValue(FooterLeftTextProperty, value);
    }

    public Brush FooterLeftForeground
    {
        get => (Brush)GetValue(FooterLeftForegroundProperty);
        set => SetValue(FooterLeftForegroundProperty, value);
    }

    public string FooterRightText
    {
        get => (string)GetValue(FooterRightTextProperty);
        set => SetValue(FooterRightTextProperty, value);
    }

    public Brush FooterRightForeground
    {
        get => (Brush)GetValue(FooterRightForegroundProperty);
        set => SetValue(FooterRightForegroundProperty, value);
    }

    public Brush CardBorderBrush
    {
        get => (Brush)GetValue(CardBorderBrushProperty);
        set => SetValue(CardBorderBrushProperty, value);
    }

    public Thickness CardMargin
    {
        get => (Thickness)GetValue(CardMarginProperty);
        set => SetValue(CardMarginProperty, value);
    }
}
