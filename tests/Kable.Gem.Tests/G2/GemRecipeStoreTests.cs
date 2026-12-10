namespace Kable.Gem.Tests.G2;

using System;
using System.IO;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Recipes;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemRecipeStoreTests : IDisposable
{
    private readonly string _tempRoot;

    public GemRecipeStoreTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "KableGemRecipeTests",
            Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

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

        Assert.NotNull(loaded);
        Assert.Equal("FMT_01", loaded.Ppid);
        Assert.Equal(new byte[] { 0x10, 0x20 }, loaded.Body.ToArray());
        Assert.True(loaded.IsFormatted);
        Assert.NotNull(loaded.CcodeCommands);
        Assert.Equal(2, loaded.CcodeCommands.Count);
        Assert.Equal("HEAT", loaded.CcodeCommands[0].Code);
        Assert.Equal(350.5, loaded.CcodeCommands[0].Parameters[0].GetF8());
        Assert.Equal(60u, loaded.CcodeCommands[0].Parameters[1].GetU4());
        Assert.Equal("PURGE", loaded.CcodeCommands[1].Code);
        Assert.Equal("N2", loaded.CcodeCommands[1].Parameters[0].GetString());
        Assert.True(loaded.CcodeCommands[1].Parameters[1].GetBoolean());
    }

    [Fact]
    public async Task FileSystemStore_DoesNotLeaveTempFilesAfterSave()
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);
        await store.SaveAsync(new GemRecipe("CLEAN_01", new byte[] { 1, 2, 3, 4 }));

        string[] tmpFiles = Directory.GetFiles(_tempRoot, "*.tmp");
        Assert.Empty(tmpFiles);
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

        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.SaveAsync(recipe));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.LoadAsync(invalidPpid));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.DeleteAsync(invalidPpid));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.ExistsAsync(invalidPpid));
    }

    [Fact]
    public async Task FileSystemStore_EmptyDirectory_ListsEmptyAndReturnsNullOrFalse()
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);

        Assert.Empty(await store.ListPpidsAsync());
        Assert.False(await store.ExistsAsync("MISSING"));
        Assert.Null(await store.LoadAsync("MISSING"));
        Assert.False(await store.DeleteAsync("MISSING"));
    }

    private static async Task VerifyCrudAndIsolationAsync(IGemRecipeStore store)
    {
        byte[] mutable = [0x01, 0x02, 0x03];
        await store.SaveAsync(new GemRecipe("RECIPE_B", mutable));
        mutable[0] = 0xFF;

        await store.SaveAsync(new GemRecipe("RECIPE_A", new byte[] { 0x0A, 0x0B }));

        Assert.True(await store.ExistsAsync("RECIPE_A"));
        Assert.False(await store.ExistsAsync("NO_SUCH"));

        var list = await store.ListPpidsAsync();
        Assert.Equal(["RECIPE_A", "RECIPE_B"], list);

        var loadedB = await store.LoadAsync("RECIPE_B");
        Assert.NotNull(loadedB);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, loadedB.Body.ToArray());

        await store.SaveAsync(new GemRecipe("RECIPE_B", new byte[] { 0x99 }));
        var overwritten = await store.LoadAsync("RECIPE_B");
        Assert.NotNull(overwritten);
        Assert.Equal(new byte[] { 0x99 }, overwritten.Body.ToArray());

        Assert.True(await store.DeleteAsync("RECIPE_A"));
        Assert.False(await store.DeleteAsync("RECIPE_A"));
        Assert.Null(await store.LoadAsync("RECIPE_A"));
        Assert.Equal(["RECIPE_B"], await store.ListPpidsAsync());
    }
}
