namespace Kable.SharedMemory.Memory;

using System.IO.MemoryMappedFiles;

internal unsafe sealed class RingBufferResources : IDisposable
{
    internal MemoryMappedFile? Mapping { get; }
    internal MemoryMappedViewAccessor? View { get; private set; }
    internal EventWaitHandle? Data { get; }
    internal EventWaitHandle? Space { get; }
    internal byte* Pointer { get; private set; }
    private bool _acquired;
    private bool _transferred;

    private RingBufferResources(string bufferName, int? capacityPowerOfTwo)
    {
        try
        {
            Mapping = capacityPowerOfTwo is int cap
                ? MemoryMappedFile.CreateNew(bufferName + "_mmf", 256L + cap, MemoryMappedFileAccess.ReadWrite)
                : MemoryMappedFile.OpenExisting(bufferName + "_mmf", MemoryMappedFileRights.ReadWrite);
            Map();
            Data = capacityPowerOfTwo.HasValue
                ? CreateEvent(bufferName + "_data_evt")
                : EventWaitHandle.OpenExisting(bufferName + "_data_evt");
            Space = capacityPowerOfTwo.HasValue
                ? CreateEvent(bufferName + "_space_evt")
                : EventWaitHandle.OpenExisting(bufferName + "_space_evt");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static RingBufferResources Create(string bufferName, int capacityPowerOfTwo)
        => new(bufferName, capacityPowerOfTwo);

    internal static RingBufferResources Open(string bufferName)
        => new(bufferName, null);

    private void Map()
    {
        View = Mapping!.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        if (View.Capacity < 256) throw new InvalidDataException("The mapping is smaller than its header.");
        byte* pointer = null;
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _acquired = true;
        Pointer = pointer + View.PointerOffset;
    }

    internal static EventWaitHandle CreateEvent(string name)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool created);
        if (created) return handle;
        handle.Dispose();
        throw new IOException("A shared memory event with this name already exists.");
    }

    internal void TransferOwnership() => _transferred = true;

    internal void ReleaseAll()
    {
        Space?.Dispose();
        Data?.Dispose();
        if (_acquired)
        {
            View!.SafeMemoryMappedViewHandle.ReleasePointer();
            _acquired = false;
        }
        View?.Dispose();
        Mapping?.Dispose();
    }

    public void Dispose()
    {
        if (_transferred) return;
        ReleaseAll();
    }
}
