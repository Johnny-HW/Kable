using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kable.ConfigStudio.Controls;

public partial class ChannelHudCard : UserControl
{
    public static readonly DependencyProperty ChannelLabelProperty = DependencyProperty.Register(
        nameof(ChannelLabel), typeof(string), typeof(ChannelHudCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ChannelValueProperty = DependencyProperty.Register(
        nameof(ChannelValue), typeof(string), typeof(ChannelHudCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText), typeof(string), typeof(ChannelHudCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeBackgroundProperty = DependencyProperty.Register(
        nameof(BadgeBackground), typeof(Brush), typeof(ChannelHudCard), new PropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty BadgeForegroundProperty = DependencyProperty.Register(
        nameof(BadgeForeground), typeof(Brush), typeof(ChannelHudCard), new PropertyMetadata(Brushes.Black));

    public static readonly DependencyProperty CardMarginProperty = DependencyProperty.Register(
        nameof(CardMargin), typeof(Thickness), typeof(ChannelHudCard),
        new PropertyMetadata(new Thickness(3, 0, 3, 0)));

    public ChannelHudCard()
    {
        InitializeComponent();
    }

    public string ChannelLabel
    {
        get => (string)GetValue(ChannelLabelProperty);
        set => SetValue(ChannelLabelProperty, value);
    }

    public string ChannelValue
    {
        get => (string)GetValue(ChannelValueProperty);
        set => SetValue(ChannelValueProperty, value);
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

    public Thickness CardMargin
    {
        get => (Thickness)GetValue(CardMarginProperty);
        set => SetValue(CardMarginProperty, value);
    }
}
