namespace Kable.Melsec;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Melsec.Protocol;

public interface IMelsecPlcClient : IAsyncDisposable
{
    bool IsConnected { get; }
    byte NetworkNo { get; set; }
    byte PcNo { get; set; }
    TimeSpan DefaultTimeout { get; set; }
    MelsecFrameType FrameType { get; }
    MelsecSeries Series { get; }
    ushort MaxWordsPerFrame { get; set; }
    ushort MaxBitsPerFrame { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task StartAsync(CancellationToken ct = default);

    Task<ushort[]> ReadWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort count, CancellationToken ct = default);
    Task<ushort[]> ReadWordsAsync(MelsecDeviceCode device, int headDeviceNo, int count, CancellationToken ct = default);
    Task<ushort[]> ReadWordsAsync(string address, int count, CancellationToken ct = default);

    Task WriteWordsAsync(MelsecDeviceCode device, int headDeviceNo, ushort[] values, CancellationToken ct = default);
    Task WriteWordsAsync(string address, ushort[] values, CancellationToken ct = default);

    Task<bool[]> ReadBitsAsync(MelsecDeviceCode device, int headDeviceNo, int count, CancellationToken ct = default);
    Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken ct = default);

    Task WriteBitsAsync(MelsecDeviceCode device, int headDeviceNo, bool[] values, CancellationToken ct = default);
    Task WriteBitsAsync(string address, bool[] values, CancellationToken ct = default);
}
