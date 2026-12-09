namespace Kable.UI.Wpf.Tests;

using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Kable.UI.Wpf.Controls;
using Xunit;

public sealed class WpfThemeAndControlsTests
{
    [Fact]
    public void IosTheme_CardsAndSemanticTokens_LoadCleanlyAndAreFrozen()
    {
        StaTestHelper.Run(_ =>
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Kable.UI.Wpf;component/Themes/IosTheme.xaml", UriKind.Absolute)
            };

            Assert.Contains(dict.MergedDictionaries, m => m.Contains("KableSurfaceCardStyle"));
            var colors = dict.MergedDictionaries.First(
                m => m.Source?.OriginalString.EndsWith("IosTheme.Colors.xaml", StringComparison.OrdinalIgnoreCase) == true);

            Assert.True(colors.Contains("KableTrafficCloseBg"));
            Assert.True(colors.Contains("KableAccentGreenText"));

            var brushes = colors.Values.OfType<SolidColorBrush>().ToList();
            Assert.NotEmpty(brushes);
            Assert.All(brushes, b => Assert.True(b.IsFrozen));
        });
    }

    [Fact]
    public void WpfControls_InstantiateCleanly_WithAllThemeResourcesResolved()
    {
        StaTestHelper.Run(_ =>
        {
            Assert.NotNull(new AlarmListView());
            Assert.NotNull(new CommandConsoleView());
            Assert.NotNull(new CommTerminalView());
            Assert.NotNull(new TelemetryStreamView());
            Assert.NotNull(new RawPacketLogStreamView());
            Assert.NotNull(new PacketCatalogView());
            Assert.NotNull(new StructCodeGenView());
            Assert.NotNull(new TransportConfigView());
            Assert.NotNull(new CodecRouterConfigView());
            Assert.NotNull(new DeviceProfileEditorView());
            Assert.NotNull(new LiveDiagnosticsBar());
        });
    }
}
