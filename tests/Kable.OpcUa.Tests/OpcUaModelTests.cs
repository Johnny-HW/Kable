namespace Kable.OpcUa.Tests;

using System;
using Common.Testing.Traits;
using Kable.OpcUa.Models;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class OpcUaModelTests
{
    [Fact]
    public void OpcUaDataValue_PropertyInitialization_PreservesValuesAndTypes()
    {
        string nodeId = "ns=2;s=Device.Chamber1.Pressure";
        double expectedValue = 101.325;
        uint statusCode = 0; // Good

        var dataValue = new OpcUaDataValue(nodeId, expectedValue, statusCode);

        dataValue.NodeId.ShouldBe(nodeId);
        dataValue.Value.ShouldBe(expectedValue);
        dataValue.StatusCode.ShouldBe(statusCode);
        dataValue.IsGood.ShouldBeTrue();
        dataValue.GetValue<double>().ShouldBe(101.325);
    }

    [Fact]
    public void OpcUaDataValue_BadStatusCode_ReportsNotGood()
    {
        string nodeId = "ns=2;s=Device.Sensor.Error";
        uint badStatusCode = 0x80000000; // Bad status bit

        var dataValue = new OpcUaDataValue(nodeId, null, badStatusCode);

        dataValue.IsGood.ShouldBeFalse();
        dataValue.Value.ShouldBeNull();
    }
}
