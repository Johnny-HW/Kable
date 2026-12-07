namespace Kable.Xgt;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Asynchronous LS ELECTRIC XGT FEnet Ethernet TCP client contract.
/// </summary>
public interface IXgtClient : IAsyncDisposable
{
    bool IsConnected { get; }
    TimeSpan DefaultTimeout { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);

    Task<byte[]> ReadBytesAsync(string variable, int byteCount, CancellationToken ct = default);
    Task WriteBytesAsync(string variable, ReadOnlyMemory<byte> data, CancellationToken ct = default);

    Task<ushort[]> ReadWordsAsync(string variable, int wordCount, CancellationToken ct = default);
    Task WriteWordsAsync(string variable, ReadOnlyMemory<ushort> words, CancellationToken ct = default);

    Task<bool> ReadBitAsync(string variable, CancellationToken ct = default);
    Task WriteBitAsync(string variable, bool value, CancellationToken ct = default);

    Task<byte[]> ReadVariableAsync(string variable, CancellationToken ct = default);
    Task WriteVariableAsync(string variable, ReadOnlyMemory<byte> data, CancellationToken ct = default);
}
