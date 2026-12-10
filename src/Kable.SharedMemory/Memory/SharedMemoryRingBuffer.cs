namespace Kable.SharedMemory.Memory;

using System.IO.MemoryMappedFiles;
using System.Threading;

/// <summary>Single-producer/single-consumer byte ring in a named Windows memory mapping.</summary>
#if NET5_0_OR_GREATER
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
public unsafe sealed partial class SharedMemoryRingBuffer : IDisposable
{
    private readonly RingBufferResources _resources;
    private readonly MmfRingBufferHeader* _header;
    private readonly byte* _dataArea;
    private readonly EventWaitHandle _dataAvailableEvent;
    private readonly EventWaitHandle _spaceAvailableEvent;
    private int _lifetimeState;

    public int Capacity { get; }
    public int Mask { get; }

    private SharedMemoryRingBuffer(string bufferName, int? newCapacity)
    {
        var resources = newCapacity is int capacityValue
            ? RingBufferResources.Create(bufferName, capacityValue)
            : RingBufferResources.Open(bufferName);
        try
        {
            _header = (MmfRingBufferHeader*)resources.Pointer;
            _dataArea = resources.Pointer + 256;
            _dataAvailableEvent = resources.Data!;
            _spaceAvailableEvent = resources.Space!;
            if (newCapacity is int capacity)
            {
                Capacity = capacity;
                Mask = capacity - 1;
                _header->Version = MmfRingBufferHeader.CurrentVersion;
                _header->Capacity = Capacity;
                _header->Mask = Mask;
                Volatile.Write(ref _header->Head, 0);
                Volatile.Write(ref _header->Tail, 0);
                Volatile.Write(ref _header->IsClosed, 0);
                Volatile.Write(ref _header->Magic, MmfRingBufferHeader.ExpectedMagic);
            }
            else
            {
                if (Volatile.Read(ref _header->Magic) != MmfRingBufferHeader.ExpectedMagic ||
                    _header->Version != MmfRingBufferHeader.CurrentVersion)
                    throw new InvalidDataException("Unsupported or incomplete shared memory header.");
                Capacity = _header->Capacity;
                Mask = _header->Mask;
                if (Capacity <= 0 || (Capacity & (Capacity - 1)) != 0 || Mask != Capacity - 1 ||
                    256L + Capacity > resources.View!.Capacity)
                    throw new InvalidDataException("Shared memory capacity or mask is outside the mapped view.");
                int closed = Volatile.Read(ref _header->IsClosed);
                if (closed is not (0 or 1)) throw new InvalidDataException("Invalid shared memory closure state.");
                if (closed == 1) throw new InvalidOperationException("The shared memory channel is closed.");
            }
            resources.TransferOwnership();
            _resources = resources;
        }
        catch
        {
            resources.Dispose();
            throw;
        }
    }

    /// <summary>Creates a new physical ring. An existing mapping is never overwritten.</summary>
    public static SharedMemoryRingBuffer Create(string bufferName, int capacityPowerOfTwo = 64 * 1024)
    {
        SharedMemoryCompat.ThrowIfNullOrWhiteSpace(bufferName, nameof(bufferName));
        if (capacityPowerOfTwo <= 0 || (capacityPowerOfTwo & (capacityPowerOfTwo - 1)) != 0)
            throw new ArgumentException("Capacity must be a positive power of two.", nameof(capacityPowerOfTwo));
        return new SharedMemoryRingBuffer(bufferName, capacityPowerOfTwo);
    }

    /// <summary>Opens and validates an existing physical ring without changing its shared state.</summary>
    public static SharedMemoryRingBuffer Open(string bufferName)
    {
        SharedMemoryCompat.ThrowIfNullOrWhiteSpace(bufferName, nameof(bufferName));
        return new SharedMemoryRingBuffer(bufferName, null);
    }
}
