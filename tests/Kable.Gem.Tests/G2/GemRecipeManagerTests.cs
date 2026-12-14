namespace Kable.Gem.Tests.G2;

using System;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.IO;
using Kable.Gem.Abstractions;
using Kable.Gem.Recipes;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemRecipeManagerTests : IDisposable
{
    private readonly TempDirectoryScope _tempScope = new("kable-gem-recipe-mgr");
    private readonly string _tempRoot;

    public GemRecipeManagerTests()
    {
        _tempRoot = _tempScope.DirectoryPath;
    }

    public void Dispose() => _tempScope.Dispose();

    [Fact]
    public async Task S7F1_LoadInquire_ReturnsExpectedPpgntCodes()
    {
        var store = new InMemoryGemRecipeStore();
        await store.SaveAsync(new GemRecipe("EXISTING", new byte[] { 1, 2 }));

        var permissive = new GemRecipeManager(store, maxRecipeSizeBytes: 1024, allowOverwrite: true);
        ((await permissive.HandleS7F1Async(SecsItem.L(SecsItem.A("NEW"), SecsItem.U4(512)))).GetBytes()[0]).ShouldBe((byte)0);
        ((await permissive.HandleS7F1Async(SecsItem.L(SecsItem.A("EXISTING"), SecsItem.U4(512)))).GetBytes()[0]).ShouldBe((byte)0);
        ((await permissive.HandleS7F1Async(SecsItem.L(SecsItem.A("TOO_BIG"), SecsItem.U4(2048)))).GetBytes()[0]).ShouldBe((byte)2);
        ((await permissive.HandleS7F1Async(SecsItem.L(SecsItem.A("   "), SecsItem.U4(10)))).GetBytes()[0]).ShouldBe((byte)3);

        var strict = new GemRecipeManager(store, maxRecipeSizeBytes: 1024, allowOverwrite: false);
        ((await strict.HandleS7F1Async(SecsItem.L(SecsItem.A("EXISTING"), SecsItem.U4(10)))).GetBytes()[0]).ShouldBe((byte)1);
    }

    [Fact]
    public async Task S7F3_And_S7F5_DownloadAndUploadUnformattedRecipe()
    {
        var store = new InMemoryGemRecipeStore();
        var manager = new GemRecipeManager(store, maxRecipeSizeBytes: 64);

        byte[] body = [0xDE, 0xAD, 0xBE, 0xEF];
        SecsItem ack = await manager.HandleS7F3Async(SecsItem.L(SecsItem.A("RCP_01"), SecsItem.B(body)));
        ack.Format.ShouldBe(SecsItemFormat.Binary);
        ack.GetBytes()[0].ShouldBe((byte)0);

        SecsItem tooBigAck = await manager.HandleS7F3Async(SecsItem.L(SecsItem.A("BIG"), SecsItem.B(new byte[128])));
        tooBigAck.GetBytes()[0].ShouldBe((byte)2);

        SecsItem upload = await manager.HandleS7F5Async(SecsItem.A("RCP_01"));
        upload.Format.ShouldBe(SecsItemFormat.List);
        upload.Count.ShouldBe(2);
        upload[0].GetString().ShouldBe("RCP_01");
        upload[1].GetBytes().ToArray().ShouldBe(body);

        SecsItem missing = await manager.HandleS7F5Async(SecsItem.A("NO_SUCH"));
        missing.Format.ShouldBe(SecsItemFormat.List);
        missing.Count.ShouldBe(0);
    }

    [Fact]
    public async Task S7F3_WithFileSystemStore_RejectsInvalidPpidWithAckc7PermissionDenied()
    {
        var store = new FileSystemGemRecipeStore(_tempRoot);
        var manager = new GemRecipeManager(store);

        SecsItem ack = await manager.HandleS7F3Async(SecsItem.L(SecsItem.A("../escape"), SecsItem.B(0x01)));
        ack.GetBytes()[0].ShouldBe((byte)1);
    }

    [Fact]
    public async Task S7F17_And_S7F19_DeleteAndDirectoryListing()
    {
        var store = new InMemoryGemRecipeStore();
        var manager = new GemRecipeManager(store);

        await store.SaveAsync(new GemRecipe("R2", new byte[] { 2 }));
        await store.SaveAsync(new GemRecipe("R1", new byte[] { 1 }));
        await store.SaveAsync(new GemRecipe("R3", new byte[] { 3 }));

        SecsItem eppd = await manager.HandleS7F19Async(null);
        eppd.Count.ShouldBe(3);
        eppd[0].GetString().ShouldBe("R1");
        eppd[1].GetString().ShouldBe("R2");
        eppd[2].GetString().ShouldBe("R3");

        SecsItem delMissing = await manager.HandleS7F17Async(SecsItem.L(SecsItem.A("R1"), SecsItem.A("NOPE")));
        delMissing.GetBytes()[0].ShouldBe((byte)4);
        (await store.ExistsAsync("R1")).ShouldBeFalse();
        (await store.ExistsAsync("R2")).ShouldBeTrue();

        SecsItem delAll = await manager.HandleS7F17Async(SecsItem.L());
        delAll.GetBytes()[0].ShouldBe((byte)0);
        (await store.ListPpidsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task S7F23_And_S7F25_FormattedRecipeRoundTrip()
    {
        var store = new InMemoryGemRecipeStore();
        var options = new GemOptions { ModelName = "ETCH-9", SoftwareRevision = "1.2.3" };
        var manager = new GemRecipeManager(store, options);

        var s7f23Body = SecsItem.L(
            SecsItem.A("FMT_RECIPE"),
            SecsItem.A("ETCH-9"),
            SecsItem.A("1.2.3"),
            SecsItem.L(
                SecsItem.L(SecsItem.A("STEP1"), SecsItem.L(SecsItem.U4(100), SecsItem.F8(2.5))),
                SecsItem.L(SecsItem.A("STEP2"), SecsItem.L(SecsItem.A("VENT")))));

        SecsItem ack = await manager.HandleS7F23Async(s7f23Body);
        ack.GetBytes()[0].ShouldBe((byte)0);

        SecsItem s7f26 = await manager.HandleS7F25Async(SecsItem.A("FMT_RECIPE"));
        s7f26.Count.ShouldBe(4);
        s7f26[0].GetString().ShouldBe("FMT_RECIPE");
        s7f26[1].GetString().ShouldBe("ETCH-9");
        s7f26[2].GetString().ShouldBe("1.2.3");
        s7f26[3].Count.ShouldBe(2);
        s7f26[3][0][0].GetString().ShouldBe("STEP1");
        s7f26[3][0][1][0].GetU4().ShouldBe(100u);
        s7f26[3][0][1][1].GetF8().ShouldBe(2.5);

        await store.SaveAsync(new GemRecipe("RAW_ONLY", new byte[] { 0x01 }, IsFormatted: false));
        SecsItem unformattedUpload = await manager.HandleS7F25Async(SecsItem.A("RAW_ONLY"));
        unformattedUpload.Count.ShouldBe(0);
    }

    [Fact]
    public async Task HandleMessageAsync_DispatchesStream7_AndThrowsFormatExceptionOnMalformedBody()
    {
        var manager = new GemRecipeManager(new InMemoryGemRecipeStore());

        var s7f3Msg = HsmsMessage.CreateData(0, 7, 3, true, 1, SecsItem.L(SecsItem.A("M1"), SecsItem.B(0x55)));
        SecsItem? s7f4 = await manager.HandleMessageAsync(s7f3Msg);
        s7f4.ShouldNotBeNull();
        s7f4.GetBytes()[0].ShouldBe((byte)0);

        var s7f19Msg = HsmsMessage.CreateData(0, 7, 19, true, 2);
        SecsItem? s7f20 = await manager.HandleMessageAsync(s7f19Msg);
        s7f20.ShouldNotBeNull();
        s7f20.Items.ShouldHaveSingleItem().GetString().ShouldBe("M1");

        var badS7F1 = HsmsMessage.CreateData(0, 7, 1, true, 3, SecsItem.A("NOT_A_LIST"));
        await Should.ThrowAsync<FormatException>(() => manager.HandleMessageAsync(badS7F1));
    }
}
