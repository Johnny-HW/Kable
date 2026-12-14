namespace Kable.Gem300.Tests.E39;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem.Routing;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E39ObjectServiceManagerTests
{
    private static (E39ObjectServiceManager Manager, GemStreamRouter Router, FakeGemTransport Transport) CreateSut()
    {
        var manager = new E39ObjectServiceManager();
        manager.RegisterObjectType(
            "Carrier",
            [
                new("ObjID", E39AttributeAccess.ReadOnly),
                new("Capacity", E39AttributeAccess.ReadOnly),
                new("Usage", E39AttributeAccess.ReadWrite, Validator: item => item.Format == SecsItemFormat.Ascii),
                new("SlotCount", E39AttributeAccess.ReadOnly)
            ],
            factory: (id, attrs) =>
            {
                var rec = new E39ObjectRecord("Carrier", id);
                rec.SetStaticAttribute("ObjID", SecsItem.A(id), readOnly: true);
                rec.SetStaticAttribute("Capacity", attrs.TryGetValue("Capacity", out var cap) ? cap : SecsItem.U1(25), readOnly: true);
                rec.SetStaticAttribute("Usage", attrs.TryGetValue("Usage", out var use) ? use : SecsItem.A("PROD"), readOnly: false, item => item.Format == SecsItemFormat.Ascii);
                rec.SetStaticAttribute("SlotCount", attrs.TryGetValue("SlotCount", out var sc) ? sc : SecsItem.U2(25), readOnly: true);
                return rec;
            },
            canHostCreate: true,
            canHostDelete: true);

        manager.RegisterObjectType(
            "Substrate",
            [new("ObjID", E39AttributeAccess.ReadOnly)],
            factory: null,
            canHostCreate: false,
            canHostDelete: false);

        var c1 = new E39ObjectRecord("Carrier", "CARR01");
        c1.SetStaticAttribute("ObjID", SecsItem.A("CARR01"), readOnly: true);
        c1.SetStaticAttribute("Capacity", SecsItem.U1(25), readOnly: true);
        c1.SetStaticAttribute("Usage", SecsItem.A("PROD"), readOnly: false, item => item.Format == SecsItemFormat.Ascii);
        c1.SetStaticAttribute("SlotCount", SecsItem.U2(25), readOnly: true);
        manager.Store.TryAdd(c1);

        var c2 = new E39ObjectRecord("Carrier", "CARR02");
        c2.SetStaticAttribute("ObjID", SecsItem.A("CARR02"), readOnly: true);
        c2.SetStaticAttribute("Capacity", SecsItem.U1(13), readOnly: true);
        c2.SetStaticAttribute("Usage", SecsItem.A("TEST"), readOnly: false, item => item.Format == SecsItemFormat.Ascii);
        c2.SetStaticAttribute("SlotCount", SecsItem.U2(13), readOnly: true);
        manager.Store.TryAdd(c2);

        var router = new GemStreamRouter();
        manager.RegisterHandlers(router);
        return (manager, router, new FakeGemTransport());
    }

    private static async Task<SecsItem> DispatchAsync(GemStreamRouter router, FakeGemTransport transport, byte function, SecsItem body)
    {
        var msg = HsmsMessage.CreateData(1, 14, function, replyExpected: true, systemBytes: 1, body);
        await router.DispatchAsync(transport, msg);
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    [Fact]
    public async Task S14F5_And_S14F7_ReturnRegisteredTypesAndAttributes()
    {
        var (_, router, transport) = CreateSut();

        SecsItem f6 = await DispatchAsync(router, transport, 5, SecsItem.L(SecsItem.A(string.Empty)));
        f6[1][0].GetU1().ShouldBe((byte)0);
        f6[0].Items.ShouldContain(i => i.GetString() == "Carrier");
        f6[0].Items.ShouldContain(i => i.GetString() == "Substrate");

        SecsItem f8 = await DispatchAsync(router, transport, 7, SecsItem.L(SecsItem.A(string.Empty), SecsItem.L(SecsItem.A("Carrier"), SecsItem.A("Missing"))));
        f8[0].Count.ShouldBe(1);
        f8[0][0][0].GetString().ShouldBe("Carrier");
        f8[0][0][1].Count.ShouldBe(4);
        f8[1][0].GetU1().ShouldBe((byte)1);
        f8[1][1][0][0].GetU4().ShouldBe(Gem300ErrorCodes.UnknownObjectType);
    }

    [Theory]
    [InlineData(E39FilterRelation.Equal, 25, 1, "CARR01")]
    [InlineData(E39FilterRelation.NotEqual, 25, 1, "CARR02")]
    [InlineData(E39FilterRelation.LessThan, 20, 1, "CARR02")]
    [InlineData(E39FilterRelation.LessThanOrEqual, 13, 1, "CARR02")]
    [InlineData(E39FilterRelation.GreaterThan, 20, 1, "CARR01")]
    [InlineData(E39FilterRelation.GreaterThanOrEqual, 25, 1, "CARR01")]
    [InlineData(E39FilterRelation.Present, 0, 2, "CARR01")]
    public async Task S14F1_FilterRelations_ReturnExpectedObjects(
        E39FilterRelation relation,
        byte threshold,
        int expectedCount,
        string firstExpectedId)
    {
        var (_, router, transport) = CreateSut();
        SecsItem body = SecsItem.L(
            SecsItem.A(string.Empty),
            SecsItem.A("Carrier"),
            SecsItem.L(),
            SecsItem.L(SecsItem.L(SecsItem.A("Capacity"), SecsItem.U1(threshold), SecsItem.U1((byte)relation))),
            SecsItem.L(SecsItem.A("Capacity"), SecsItem.A("Usage")));

        SecsItem f2 = await DispatchAsync(router, transport, 1, body);
        f2[1][0].GetU1().ShouldBe((byte)0);
        f2[0].Count.ShouldBe(expectedCount);
        f2[0][0][0].GetString().ShouldBe(firstExpectedId);
    }

    [Theory]
    [InlineData("Carrier:CARR01", "Carrier", "Usage", true, 0u)]
    [InlineData("Carrier:CARR01", "Carrier", "Capacity", false, Gem300ErrorCodes.ReadOnlyAttributeAccessDenied)]
    [InlineData("Carrier:CARR01", "Carrier", "MissingAttr", false, Gem300ErrorCodes.UnknownAttributeName)]
    [InlineData("Carrier:CARR01", "Carrier", "Usage", false, Gem300ErrorCodes.InvalidAttributeValue, true)]
    [InlineData("UnknownType:X", "UnknownType", "Usage", false, Gem300ErrorCodes.UnknownObjectType)]
    public async Task S14F3_SetAttr_EnforcesAccessAndValidation(
        string spec,
        string objType,
        string attrName,
        bool expectSuccess,
        uint expectedErrorCode,
        bool invalidValueType = false)
    {
        var (_, router, transport) = CreateSut();
        SecsItem newVal = invalidValueType ? SecsItem.U4(999) : SecsItem.A("ENG");
        SecsItem body = SecsItem.L(
            SecsItem.A(spec),
            SecsItem.A(objType),
            SecsItem.L(),
            SecsItem.L(SecsItem.L(SecsItem.A(attrName), newVal)));

        SecsItem f4 = await DispatchAsync(router, transport, 3, body);
        if (expectSuccess)
        {
            f4[1][0].GetU1().ShouldBe((byte)0);
            f4[0][0][1][0][1].GetString().ShouldBe("ENG");
        }
        else
        {
            f4[1][0].GetU1().ShouldBe((byte)1);
            f4[1][1][0][0].GetU4().ShouldBe(expectedErrorCode);
        }
    }

    [Theory]
    [InlineData("Carrier:CARR99", "Carrier", "CARR99", 0, 0u)]
    [InlineData("Carrier:CARR01", "Carrier", "CARR01", 1, Gem300ErrorCodes.DuplicateObject)]
    [InlineData("Substrate:SUB01", "Substrate", "SUB01", 1, Gem300ErrorCodes.CannotPerformNow)]
    [InlineData("Ghost:G1", "Ghost", "G1", 1, Gem300ErrorCodes.UnknownTargetObjectType)]
    public async Task S14F9_CreateObject_HandlesValidAndRejectedCreation(
        string spec,
        string objType,
        string objId,
        byte expectedObjAck,
        uint expectedErrorCode)
    {
        var (manager, router, transport) = CreateSut();
        SecsItem body = SecsItem.L(
            SecsItem.A(spec),
            SecsItem.A(objType),
            SecsItem.L(SecsItem.L(SecsItem.A("OBJID"), SecsItem.A(objId))));

        SecsItem f10 = await DispatchAsync(router, transport, 9, body);
        f10[2][0].GetU1().ShouldBe(expectedObjAck);
        if (expectedObjAck == 0)
        {
            manager.Store.TryGet(objType, objId, out _).ShouldBeTrue();
        }
        else
        {
            f10[2][1][0][0].GetU4().ShouldBe(expectedErrorCode);
        }
    }

    [Theory]
    [InlineData(true, "Carrier:CARR01", 0, 0u)]
    [InlineData(false, "Carrier:CARR02", 0, 0u)]
    [InlineData(true, "Carrier:MISSING", 1, Gem300ErrorCodes.UnknownObjectInSpecifier)]
    public async Task S14F11_DeleteObject_Supports2And3ItemForms(
        bool twoItemForm,
        string target,
        byte expectedObjAck,
        uint expectedErrorCode)
    {
        var (manager, router, transport) = CreateSut();
        SecsItem body = twoItemForm
            ? SecsItem.L(SecsItem.A(target), SecsItem.L())
            : SecsItem.L(SecsItem.A(target), SecsItem.A("Carrier"), SecsItem.L(SecsItem.A("CARR02")));

        SecsItem f12 = await DispatchAsync(router, transport, 11, body);
        f12[1][0].GetU1().ShouldBe(expectedObjAck);
        if (expectedObjAck == 0)
        {
            string id = target.Split(':')[1];
            manager.Store.TryGet("Carrier", id, out _).ShouldBeFalse();
        }
        else
        {
            f12[1][1][0][0].GetU4().ShouldBe(expectedErrorCode);
        }
    }

    [Theory]
    [InlineData((byte)13, false, "START", true, 0u)]
    [InlineData((byte)15, true, "START", true, 0u)]
    [InlineData((byte)15, false, "START", true, 0u)]
    [InlineData((byte)13, false, "UNKNOWN_CMD", false, Gem300ErrorCodes.CannotPerformNow)]
    public async Task S14F13_And_S14F15_ActionHandlers_DispatchAndReturnStatus(
        byte function,
        bool fiveItemS14F15,
        string command,
        bool expectSuccess,
        uint expectedErrorCode)
    {
        var (manager, router, transport) = CreateSut();
        bool? observedSupervised = null;
        manager.RegisterActionHandler("Carrier", "START", req =>
        {
            observedSupervised = req.IsSupervised;
            return E39ActionResult.Ok(new KeyValuePair<string, SecsItem>("STATUS", SecsItem.A("STARTED")));
        });

        SecsItem paramsList = SecsItem.L(SecsItem.L(SecsItem.A("RECIPE"), SecsItem.A("RCP1")));
        SecsItem body = function == 13
            ? SecsItem.L(SecsItem.A("Carrier:CARR01"), SecsItem.A(command), paramsList)
            : (fiveItemS14F15
                ? SecsItem.L(SecsItem.A("Carrier:CARR01"), SecsItem.A("Carrier"), SecsItem.L(SecsItem.A("CARR01")), SecsItem.A(command), paramsList)
                : SecsItem.L(SecsItem.A("Carrier:CARR01"), SecsItem.A("Carrier"), SecsItem.A("CARR01"), SecsItem.L(SecsItem.A(command), paramsList)));

        SecsItem reply = await DispatchAsync(router, transport, function, body);
        if (expectSuccess)
        {
            reply[1][0].GetU1().ShouldBe((byte)0);
            reply[0][0][0].GetString().ShouldBe("STATUS");
            reply[0][0][1].GetString().ShouldBe("STARTED");
            observedSupervised.ShouldBe(function == 15);
        }
        else
        {
            reply[1][0].GetU1().ShouldBe((byte)1);
            reply[1][1][0][0].GetU4().ShouldBe(expectedErrorCode);
        }
    }

    [Fact]
    public async Task Router_SendsS9F7_WhenS14PayloadMalformed()
    {
        var (_, router, transport) = CreateSut();
        var bad = HsmsMessage.CreateData(1, 14, 1, replyExpected: true, systemBytes: 9, SecsItem.A("BAD"));
        await router.DispatchAsync(transport, bad);

        transport.Replies.ShouldBeEmpty();
        transport.S9Errors.TryDequeue(out var err).ShouldBeTrue();
        err.Function.ShouldBe((byte)7);
    }
}
