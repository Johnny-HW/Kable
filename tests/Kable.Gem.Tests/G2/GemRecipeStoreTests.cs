namespace Kable.Gem.Tests.G2;

using System;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.IO;
using Kable.Gem.Abstractions;
using Kable.Gem.Recipes;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemRecipeStoreTests : IDisposable
{
    private readonly TempDirectoryScope _tempScope = new("kable-gem-recipe");
    private readonly string _tempRoot;

    public GemRecipeStoreTests()
    {
        _tempRoot = _tempScope.DirectoryPath;
    }

    public void Dispose() => _tempScope.Dispose();

    [Fact]
    public async Task InMemoryStore_SaveLoadOverwriteListDelete_BehavesAsExpected()
    {
        var store = new InMemoryGemRecipeStore();
        await VerifyCrudAndIsolationAsync(store);
    }

    [Fact]
    public async Task FileSystemStore_SaveLoadOverwriteListDelete_PersistsAcrossInstances()
    {
        var store1 = new FileSystemGemRecipeStore(_tempRoot);
        await VerifyCrudAndIsolationAsync(store1);

        var formatted = new GemRecipe(
            "FMT_01",
            new byte[] { 0x10, 0x20 },
            IsFormatted: true,
            [
                new GemCcodeCommand("HEAT", [SecsItem.F8(350.5), SecsItem.U4(60)]),
                new GemCcodeCommand("PURGE", [SecsItem.A("N2"), SecsItem.Bool(true)])
            ]);

        await store1.SaveAsync(formatted);

        var store2 = new FileSystemGemRecipeStore(_tempRoot);
        var loaded = await store2.LoadAsync("FMT_01");

        loaded.ShouldNotBeNull();
        loaded.Ppid.ShouldBe("FMT_01");
        loaded.Body.ToArray().ShouldBe(new byte[] { 0x10, 0x20 });
        loaded.IsFormatted.ShouldBeTrue();
        loaded.CcodeCommands.ShouldNotBeNull();
        loaded.CcodeCommands.Count.ShouldBe(2);
        loaded.CcodeCommands[0].Code.ShouldBe("HEAT");
        loaded.CcodeCommands[0].Parameters[0].GetF8().ShouldBe(350.5);
        loaded.CcodeCommands[0].Parameters[1].GetU4().ShouldBe(60u);
        loaded.CcodeCommands[1].Code.ShouldBe("PURGE");
        loaded.CcodeCommands[1].Parameters[0].GetString().ShouldBe("N2");
        loaded.CcodeCommands[1].Parameters[1].GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task FileSystemStore_DoesNotLeaveTempFilesAfterSave()
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);
        await store.SaveAsync(new GemRecipe("CLEAN_01", new byte[] { 1, 2, 3, 4 }));

        string[] tmpFiles = Directory.GetFiles(_tempRoot, "*.tmp");
        tmpFiles.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    [InlineData("sub/recipe")]
    [InlineData("sub\\recipe")]
    [InlineData("a..b")]
    [InlineData("C:\\Windows\\System32\\cmd")]
    [InlineData("/etc/passwd")]
    [InlineData("recipe:stream")]
    [InlineData("bad\0name")]
    [InlineData("CON")]
    [InlineData("nul")]
    public async Task FileSystemStore_RejectsPathTraversalAndInvalidPpid(string invalidPpid)
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);
        var recipe = new GemRecipe(invalidPpid, new byte[] { 0x01 });

        await Should.ThrowAsync<ArgumentException>(() => store.SaveAsync(recipe));
        await Should.ThrowAsync<ArgumentException>(() => store.LoadAsync(invalidPpid));
        await Should.ThrowAsync<ArgumentException>(() => store.DeleteAsync(invalidPpid));
        await Should.ThrowAsync<ArgumentException>(() => store.ExistsAsync(invalidPpid));
    }

    [Fact]
    public async Task FileSystemStore_EmptyDirectory_ListsEmptyAndReturnsNullOrFalse()
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);

        (await store.ListPpidsAsync()).ShouldBeEmpty();
        (await store.ExistsAsync("MISSING")).ShouldBeFalse();
        (await store.LoadAsync("MISSING")).ShouldBeNull();
        (await store.DeleteAsync("MISSING")).ShouldBeFalse();
    }

    private static async Task VerifyCrudAndIsolationAsync(IGemRecipeStore store)
    {
        byte[] mutable = [0x01, 0x02, 0x03];
        await store.SaveAsync(new GemRecipe("RECIPE_B", mutable));
        mutable[0] = 0xFF;

        await store.SaveAsync(new GemRecipe("RECIPE_A", new byte[] { 0x0A, 0x0B }));

        (await store.ExistsAsync("RECIPE_A")).ShouldBeTrue();
        (await store.ExistsAsync("NO_SUCH")).ShouldBeFalse();

        var list = await store.ListPpidsAsync();
        list.ShouldBe(["RECIPE_A", "RECIPE_B"]);

        var loadedB = await store.LoadAsync("RECIPE_B");
        loadedB.ShouldNotBeNull();
        loadedB.Body.ToArray().ShouldBe(new byte[] { 0x01, 0x02, 0x03 });

        await store.SaveAsync(new GemRecipe("RECIPE_B", new byte[] { 0x99 }));
        var overwritten = await store.LoadAsync("RECIPE_B");
        overwritten.ShouldNotBeNull();
        overwritten.Body.ToArray().ShouldBe(new byte[] { 0x99 });

        (await store.DeleteAsync("RECIPE_A")).ShouldBeTrue();
        (await store.DeleteAsync("RECIPE_A")).ShouldBeFalse();
        (await store.LoadAsync("RECIPE_A")).ShouldBeNull();
        (await store.ListPpidsAsync()).ShouldBe(["RECIPE_B"]);
    }
}
