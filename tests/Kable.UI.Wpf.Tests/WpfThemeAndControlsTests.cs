namespace Kable.UI.Wpf.Tests;

using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Common.Testing.Traits;
using Kable.UI.Wpf.Controls;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.UI)]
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

            dict.MergedDictionaries.ShouldContain(m => m.Contains("KableSurfaceCardStyle"));
            var colors = dict.MergedDictionaries.First(
                m => m.Source?.OriginalString.EndsWith("IosTheme.Colors.xaml", StringComparison.OrdinalIgnoreCase) == true);

            colors.Contains("KableTrafficCloseBg").ShouldBeTrue();
            colors.Contains("KableAccentGreenText").ShouldBeTrue();

            var brushes = colors.Values.OfType<SolidColorBrush>().ToList();
            brushes.ShouldNotBeEmpty();
            brushes.ShouldAllBe(b => b.IsFrozen);
        });
    }

    [Fact]
    public void WpfControls_InstantiateCleanly_WithAllThemeResourcesResolved()
    {
        StaTestHelper.Run(_ =>
        {
            new AlarmListView().ShouldNotBeNull();
            new CommandConsoleView().ShouldNotBeNull();
            new CommTerminalView().ShouldNotBeNull();
            new TelemetryStreamView().ShouldNotBeNull();
            new RawPacketLogStreamView().ShouldNotBeNull();
            new PacketCatalogView().ShouldNotBeNull();
            new StructCodeGenView().ShouldNotBeNull();
            new TransportConfigView().ShouldNotBeNull();
            new CodecRouterConfigView().ShouldNotBeNull();
            new DeviceProfileEditorView().ShouldNotBeNull();
            new LiveDiagnosticsBar().ShouldNotBeNull();
        });
    }
}
