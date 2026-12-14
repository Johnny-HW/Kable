namespace Kable.SharedMemory.Tests.Memory;

using Common.Testing.Traits;
using Kable.SharedMemory.Memory;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class RingBufferResourceTests
{
    [Fact]
    public void PartialAcquisition_Dispose_ClosesEveryOwnedHandleWithoutGc()
    {
        string name = "resources_" + Guid.NewGuid().ToString("N");
        using var resources = RingBufferResources.Create(name, 256);
        var mapping = resources.Mapping!.SafeMemoryMappedFileHandle;
        var view = resources.View!.SafeMemoryMappedViewHandle;
        var data = resources.Data!.SafeWaitHandle;
        var space = resources.Space!.SafeWaitHandle;
        resources.Dispose();
        mapping.IsClosed.ShouldBeTrue();
        view.IsClosed.ShouldBeTrue();
        data.IsClosed.ShouldBeTrue();
        space.IsClosed.ShouldBeTrue();
    }
}
