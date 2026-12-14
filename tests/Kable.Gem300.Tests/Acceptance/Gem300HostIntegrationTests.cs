namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E94;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class Gem300HostIntegrationTests
{
    [Fact]
    public async Task HostSimulator_E39AndE40AndE87Operations_RoundTripOverLoopback()
    {
        await using var pair = await Gem300AcceptancePair.CreateAsync();
        IGem300Engine eq = pair.Equipment;
        var host = pair.Host;

        await host.Gem.EstablishCommAsync();
        (await host.Gem.RequestOfflineAsync()).ShouldBe((byte)0);
        (await host.Gem.RequestOnlineAsync()).ShouldBe((byte)0);

        // E39 custom host-creatable type for S14F3/9/11/13 verification
        eq.E39.RegisterObjectType(
            "RecipeRecipeNote",
            [new("ObjID"), new("Note", E39AttributeAccess.ReadWrite, SecsItem.A("init"))],
            factory: (id, attrs) =>
            {
                var rec = new E39ObjectRecord("RecipeRecipeNote", id);
                rec.SetStaticAttribute("ObjID", SecsItem.A(id), readOnly: true);
                rec.SetStaticAttribute("Note", attrs.TryGetValue("Note", out SecsItem? v) ? v : SecsItem.A("init"));
                return rec;
            },
            canHostCreate: true,
            canHostDelete: true);
        eq.E39.RegisterActionHandler(
            "RecipeRecipeNote",
            "Ping",
            req => E39ActionResult.Ok(new KeyValuePair<string, SecsItem>("Echo", SecsItem.A(req.ObjectId))));

        var created = await host.E39.CreateObjectAsync("RecipeRecipeNote:NOTE-1", "RecipeRecipeNote");
        created.Status.Succeeded.ShouldBeTrue();

        var updated = await host.E39.SetAttributesAsync(
            "RecipeRecipeNote:NOTE-1",
            "RecipeRecipeNote",
            ["NOTE-1"],
            new Dictionary<string, SecsItem>(StringComparer.Ordinal) { ["Note"] = SecsItem.A("updated") });
        updated.Status.Succeeded.ShouldBeTrue();
        updated.Objects[0].Attributes["Note"].GetString().ShouldBe("updated");

        var ping = await host.E39.ExecuteActionAsync("RecipeRecipeNote:NOTE-1", "Ping");
        ping.Status.Succeeded.ShouldBeTrue();
        ping.Results["Echo"].GetString().ShouldBe("NOTE-1");

        var deleted = await host.E39.DeleteObjectAsync("RecipeRecipeNote:NOTE-1", "RecipeRecipeNote", ["NOTE-1"]);
        deleted.Status.Succeeded.ShouldBeTrue();

        // E87 Bind + CancelBind
        (await host.E87.BindCarrierAsync(1, "CARR-BIND", 2)).Succeeded.ShouldBeTrue();
        (await host.E87.CancelBindAsync(2, "CARR-BIND", 2)).Succeeded.ShouldBeTrue();

        // E40 MultiCreate (S16F15), ProcessJobCommand (S16F5), Dequeue (S16F17)
        var multi = await host.E40.MultiCreateProcessJobsAsync(10,
        [
            new E40ProcessJobCreateRequest(10, "PJ-M1", E40MaterialFormat.Carriers, [new E40MaterialSpec("C1", [1])],
                new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "R1", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, []),
            new E40ProcessJobCreateRequest(10, "PJ-M2", E40MaterialFormat.Carriers, [new E40MaterialSpec("C2", [1])],
                new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "R2", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, [])
        ]);
        multi.Succeeded.ShouldBeTrue();
        multi.JobIds.ShouldBe(["PJ-M1", "PJ-M2"]);

        (await host.E40.SendProcessJobCommandAsync(11, "PJ-M1", E40ProcessJobCommand.Start)).Succeeded.ShouldBeTrue();
        (await host.E40.SendProcessJobCommandAsync(12, "PJ-M1", E40ProcessJobCommand.Pause)).Succeeded.ShouldBeTrue();
        (await host.E40.DequeueProcessJobsAsync(13, ["PJ-M2"])).Succeeded.ShouldBeTrue();

        // E94 ControlJob S14F13 action
        (await host.E40.MultiCreateProcessJobsAsync(14,
        [
            new E40ProcessJobCreateRequest(14, "PJ-C1", E40MaterialFormat.Carriers, [new E40MaterialSpec("C3", [1])],
                new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "R3", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, [])
        ])).Succeeded.ShouldBeTrue();
        (await host.E40.CreateControlJobAsync(
            new E94ControlJobCreateRequest("CJ-H1", ["C3"], ["PJ-C1"], E94StartMethod.HostStart))).Status.Succeeded.ShouldBeTrue();
        (await host.E39.ExecuteActionAsync("ControlJob:CJ-H1", "Start")).Status.Succeeded.ShouldBeTrue();
        eq.E94.TryGetControlJob("CJ-H1", out E94ControlJob? cj).ShouldBeTrue();
        cj!.State.ShouldBe(E94ControlJobState.Executing);
    }
}
