using System.Globalization;
using System.Linq;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.ProtocolPack.Loading;
using Kable.ProtocolPack.Models;
using Kable.ProtocolPack.Tests.Support;
using Shouldly;
using Xunit;

namespace Kable.ProtocolPack.Tests.Loading;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ProtocolPackYamlRoundtripTests
{
    [Fact]
    public void Roundtrip_MassHunter_PreservesNameAndMatch()
    {
        var original = ProtocolPackLoader.Load(PackTestFolder.MassHunter);
        var reloaded = ReloadToTemp(original);

        reloaded.Name.ShouldBe(original.Name);
        reloaded.Codec.ShouldBe(original.Codec);
        reloaded.Commands.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(original.Commands.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal));
        reloaded.Commands.Select(c => c.Match).OrderBy(m => m, StringComparer.Ordinal)
            .ShouldBe(original.Commands.Select(c => c.Match).OrderBy(m => m, StringComparer.Ordinal));
    }

    [Fact]
    public void Roundtrip_AbbTalys_PreservesMapNamesAndValues()
    {
        var original = ProtocolPackLoader.Load(PackTestFolder.AbbTalys);
        var reloaded = ReloadToTemp(original);

        reloaded.Name.ShouldBe(original.Name);
        AssertMapsEquivalent(original.Maps, reloaded.Maps);

        var status = reloaded.Maps.Single(m => m.Name == "StatusBlock");
        status.Values.Select(ToInt32).ToArray().ShouldBe(new[] { 1, 0, 42 });
    }

    [Fact]
    public void Roundtrip_LinePlc_PreservesMapNamesCodesAndValues()
    {
        var original = ProtocolPackLoader.Load(PackTestFolder.LinePlc);
        var reloaded = ReloadToTemp(original);

        reloaded.Name.ShouldBe(original.Name);
        reloaded.Maps.Select(m => m.Code).OrderBy(c => c, StringComparer.Ordinal)
            .ShouldBe(original.Maps.Select(m => m.Code).OrderBy(c => c, StringComparer.Ordinal));
        AssertMapsEquivalent(original.Maps, reloaded.Maps);
    }

    private static ProtocolPackDocument ReloadToTemp(ProtocolPackDocument original)
    {
        using var scope = new TempDirectoryScope("kable-pp-roundtrip");
        ProtocolPackLoader.Save(scope.DirectoryPath, original);
        return ProtocolPackLoader.Load(scope.DirectoryPath);
    }

    private static void AssertMapsEquivalent(IList<MapSpec> expected, IList<MapSpec> actual)
    {
        actual.Count.ShouldBe(expected.Count);
        var actualByName = actual.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var map in expected)
        {
            actualByName.ShouldContainKey(map.Name);
            var copy = actualByName[map.Name];
            copy.Table.ShouldBe(map.Table);
            copy.Code.ShouldBe(map.Code);
            copy.Addr.ShouldBe(map.Addr);
            NormalizeValues(copy.Values).ShouldBe(NormalizeValues(map.Values));
        }
    }

    private static int[] NormalizeValues(IList<object> values)
    {
        return values.Select(ToInt32).ToArray();
    }

    private static int ToInt32(object value)
    {
        if (value is bool flag)
        {
            return flag ? 1 : 0;
        }

        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }
}
