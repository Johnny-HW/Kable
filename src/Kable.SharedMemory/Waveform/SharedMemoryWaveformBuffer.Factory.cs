namespace Kable.SharedMemory.Waveform;

using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

public unsafe sealed partial class SharedMemoryWaveformBuffer
{
    /// <summary>Creates a new named buffer. An existing buffer is never reset; use Open to attach.</summary>
    public static SharedMemoryWaveformBuffer Create(string bufferName, int capacityPowerOfTwo = 16384)
    {
        SharedMemoryCompat.ThrowIfNullOrWhiteSpace(bufferName, nameof(bufferName));
        if (capacityPowerOfTwo <= 0 || (capacityPowerOfTwo & (capacityPowerOfTwo - 1)) != 0)
            throw new ArgumentException("Capacity must be a positive power of two.", nameof(capacityPowerOfTwo));
        return new SharedMemoryWaveformBuffer(bufferName, isCreator: true, capacityPowerOfTwo);
    }

    public static SharedMemoryWaveformBuffer Open(string bufferName)
    {
        SharedMemoryCompat.ThrowIfNullOrWhiteSpace(bufferName, nameof(bufferName));
        return new SharedMemoryWaveformBuffer(bufferName, isCreator: false, 0);
    }

    private static (string MmfName, string EvtName) GetKernelObjectNames(string name)
        => ($"{name}_wave_mmf", $"{name}_wave_evt");
}
