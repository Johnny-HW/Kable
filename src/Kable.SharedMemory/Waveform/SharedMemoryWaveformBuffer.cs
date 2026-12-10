namespace Kable.SharedMemory.Waveform;

using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// 고주파 아날로그 파형 및 계측 텔레메트리를 위한 슬롯 구조체 (샘플 타임스탬프, 채널 ID, 값)
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct WaveformSample
{
    public long TimestampTicks;
    public int ChannelId;
    public double Value;

    public WaveformSample(int channelId, double value, long timestampTicks = 0)
    {
        ChannelId = channelId;
        Value = value;
        TimestampTicks = timestampTicks == 0 ? DateTime.UtcNow.Ticks : timestampTicks;
    }
}

/// <summary>
/// 파형 버퍼 MMF 헤더
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 256)]
public struct WaveformBufferHeader
{
    public const uint MagicVal = 0x57415645; // 'WAVE'

    [FieldOffset(0)]
    public uint Magic;

    [FieldOffset(4)]
    public int Capacity;

    [FieldOffset(8)]
    public int Mask;

    [FieldOffset(64)]
    public long Head;

    [FieldOffset(128)]
    public long Tail;

    [FieldOffset(192)]
    public int IsClosed;
}

/// <summary>
/// 초당 수천~수만 회의 고주파 파형 샘플을 Zero-Copy로 교환하는 SPSC MMF 파형 버퍼.
/// </summary>
#if NET5_0_OR_GREATER
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
public unsafe sealed partial class SharedMemoryWaveformBuffer : IDisposable
{
    private const int Disposing = int.MinValue;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private readonly byte* _pointer;
    private readonly WaveformBufferHeader* _header;
    private readonly WaveformSample* _samples;
    private readonly EventWaitHandle _dataEvent;
    private int _lifetimeState;

    public int Capacity { get; }
    public int Mask { get; }
    public bool IsClosed
    {
        get
        {
            EnterOrThrow();
            try { return Volatile.Read(ref _header->IsClosed) != 0; }
            finally { Exit(); }
        }
    }

    private SharedMemoryWaveformBuffer(string bufferName, bool isCreator, int requestedCapacity)
    {
        var (mmfName, evtName) = GetKernelObjectNames(bufferName);
        long totalBytes = isCreator ? 256L + (long)requestedCapacity * sizeof(WaveformSample) : 0L;
        bool acquired = false;
        try
        {
            if (isCreator)
            {
                try
                {
                    _mmf = MemoryMappedFile.CreateNew(mmfName, totalBytes, MemoryMappedFileAccess.ReadWrite);
                }
                catch (IOException error) when ((error.HResult & 0xFFFF) is 183 or 80)
                {
                    var duplicate = new IOException(
                        $"Waveform buffer '{bufferName}' already exists; initialization stopped. " +
                        "Check for a duplicate application instance or buffer name. " +
                        "Use Open only when intentionally attaching to the existing buffer. Existing data was not changed.", error);
                    duplicate.Data["ErrorCode"] = "DUPLICATE_WAVEFORM_BUFFER";
                    duplicate.Data["BufferName"] = bufferName;
                    throw duplicate;
                }
            }
            else
            {
                _mmf = MemoryMappedFile.OpenExisting(mmfName, MemoryMappedFileRights.ReadWrite);
            }

            _accessor = _mmf.CreateViewAccessor(0, totalBytes, MemoryMappedFileAccess.ReadWrite);
            if (_accessor.Capacity < 256) throw new InvalidOperationException("Waveform header is incomplete.");

            byte* pointer = null;
            _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            acquired = true;
            _pointer = pointer;
            _header = (WaveformBufferHeader*)pointer;
            _samples = (WaveformSample*)(pointer + 256);

            if (isCreator)
            {
                _dataEvent = CreateWaveformEvent(evtName);
                (Capacity, Mask) = InitializeHeader(_header, requestedCapacity);
            }
            else
            {
                _dataEvent = EventWaitHandle.OpenExisting(evtName);
                (Capacity, Mask) = ValidateHeader(_header, _accessor.Capacity);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SharedMemoryWaveformBuffer] Init cleanup: {ex.Message}");
            _dataEvent?.Dispose();
            if (acquired) _accessor!.SafeMemoryMappedViewHandle.ReleasePointer();
            _accessor?.Dispose();
            _mmf?.Dispose();
            throw;
        }
    }

    private static EventWaitHandle CreateWaveformEvent(string evtName)
    {
        var evt = new EventWaitHandle(false, EventResetMode.AutoReset, evtName, out bool createdNew);
        if (createdNew) return evt;
        evt.Dispose();
        var duplicate = new IOException($"Waveform event '{evtName}' already exists; initialization stopped.");
        duplicate.Data["ErrorCode"] = "DUPLICATE_WAVEFORM_EVENT";
        throw duplicate;
    }

    private static (int Capacity, int Mask) InitializeHeader(WaveformBufferHeader* header, int requestedCapacity)
    {
        int mask = requestedCapacity - 1;
        header->Capacity = requestedCapacity;
        header->Mask = mask;
        Volatile.Write(ref header->Head, 0);
        Volatile.Write(ref header->Tail, 0);
        Volatile.Write(ref header->IsClosed, 0);
        Volatile.Write(ref header->Magic, WaveformBufferHeader.MagicVal);
        return (requestedCapacity, mask);
    }

    private static (int Capacity, int Mask) ValidateHeader(WaveformBufferHeader* header, long accessorCapacity)
    {
        if (Volatile.Read(ref header->Magic) != WaveformBufferHeader.MagicVal)
            throw new InvalidOperationException("Invalid waveform buffer magic.");
        int capacity = header->Capacity;
        int mask = header->Mask;
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0 || mask != capacity - 1 ||
            accessorCapacity < 256L + (long)capacity * sizeof(WaveformSample))
            throw new InvalidOperationException("Invalid waveform buffer capacity or mapping size.");
        return (capacity, mask);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWrite(in WaveformSample sample)
    {
        EnterOrThrow();
        try
        {
            if (Volatile.Read(ref _header->IsClosed) != 0) return false;

            long head = Volatile.Read(ref _header->Head);
            long tail = Volatile.Read(ref _header->Tail);
            if (!AreOffsetsValid(head, tail))
            {
                CloseCore();
                return false;
            }

            if (head - tail >= Capacity) return false; // Buffer full

            _samples[head & Mask] = sample;
            Volatile.Write(ref _header->Head, head + 1);
            _dataEvent.Set();
            return true;
        }
        finally { Exit(); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int WriteBatch(ReadOnlySpan<WaveformSample> samples)
    {
        EnterOrThrow();
        try
        {
            if (samples.IsEmpty || Volatile.Read(ref _header->IsClosed) != 0) return 0;

            long head = Volatile.Read(ref _header->Head);
            long tail = Volatile.Read(ref _header->Tail);
            if (!AreOffsetsValid(head, tail))
            {
                CloseCore();
                return 0;
            }

            long available = Capacity - (head - tail);
            if (available <= 0) return 0;

            int toWrite = (int)Math.Min(samples.Length, available);
            for (int i = 0; i < toWrite; i++)
            {
                _samples[(head + i) & Mask] = samples[i];
            }

            Volatile.Write(ref _header->Head, head + toWrite);
            _dataEvent.Set();
            return toWrite;
        }
        finally { Exit(); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead(out WaveformSample sample)
    {
        EnterOrThrow();
        try
        {
            long tail = Volatile.Read(ref _header->Tail);
            long head = Volatile.Read(ref _header->Head);
            if (!AreOffsetsValid(head, tail))
            {
                CloseCore();
                sample = default;
                return false;
            }

            if (tail >= head)
            {
                sample = default;
                return false;
            }

            sample = _samples[tail & Mask];
            Volatile.Write(ref _header->Tail, tail + 1);
            return true;
        }
        finally { Exit(); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadBatch(Span<WaveformSample> destination)
    {
        EnterOrThrow();
        try
        {
            if (destination.IsEmpty) return 0;

            long tail = Volatile.Read(ref _header->Tail);
            long head = Volatile.Read(ref _header->Head);
            if (!AreOffsetsValid(head, tail))
            {
                CloseCore();
                return 0;
            }

            long available = head - tail;
            if (available <= 0) return 0;

            int toRead = (int)Math.Min(destination.Length, available);
            for (int i = 0; i < toRead; i++)
            {
                destination[i] = _samples[(tail + i) & Mask];
            }

            Volatile.Write(ref _header->Tail, tail + toRead);
            return toRead;
        }
        finally { Exit(); }
    }
}
