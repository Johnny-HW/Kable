namespace Kable.S7;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.S7.Protocol;

/// <summary>
/// Asynchronous Siemens S7comm client (RFC1006 ISO-on-TCP, TCP port 102).
/// </summary>
public interface IS7Client : IAsyncDisposable
{
    bool IsConnected { get; }
    ushort NegotiatedPduSize { get; }
    ushort NegotiatedMaxAmqCalling { get; }
    TimeSpan DefaultTimeout { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);

    Task<byte[]> ReadBytesAsync(S7Area area, ushort dbNumber, int byteOffset, int length, CancellationToken ct = default);
    Task<byte[]> ReadBytesAsync(string address, int length, CancellationToken ct = default);

    Task WriteBytesAsync(S7Area area, ushort dbNumber, int byteOffset, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task WriteBytesAsync(string address, ReadOnlyMemory<byte> data, CancellationToken ct = default);

    Task<bool> ReadBitAsync(S7Area area, ushort dbNumber, int byteOffset, byte bitOffset, CancellationToken ct = default);
    Task<bool> ReadBitAsync(string address, CancellationToken ct = default);

    Task WriteBitAsync(S7Area area, ushort dbNumber, int byteOffset, byte bitOffset, bool value, CancellationToken ct = default);
    Task WriteBitAsync(string address, bool value, CancellationToken ct = default);

    Task<short> ReadInt16Async(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default);
    Task<short> ReadInt16Async(string address, CancellationToken ct = default);

    Task<int> ReadInt32Async(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default);
    Task<int> ReadInt32Async(string address, CancellationToken ct = default);

    Task<float> ReadSingleAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default);
    Task<float> ReadSingleAsync(string address, CancellationToken ct = default);

    Task WriteInt16Async(S7Area area, ushort dbNumber, int byteOffset, short value, CancellationToken ct = default);
    Task WriteInt16Async(string address, short value, CancellationToken ct = default);

    Task WriteInt32Async(S7Area area, ushort dbNumber, int byteOffset, int value, CancellationToken ct = default);
    Task WriteInt32Async(string address, int value, CancellationToken ct = default);

    Task WriteSingleAsync(S7Area area, ushort dbNumber, int byteOffset, float value, CancellationToken ct = default);
    Task WriteSingleAsync(string address, float value, CancellationToken ct = default);

    Task<IReadOnlyList<byte[]>> ReadMultipleVarsAsync(IReadOnlyList<S7DataItem> items, CancellationToken ct = default);
    Task WriteMultipleVarsAsync(IReadOnlyList<S7WriteItem> items, CancellationToken ct = default);

    Task<string> ReadS7StringAsync(S7Area area, ushort dbNumber, int byteOffset, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task<string> ReadS7StringAsync(string address, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task WriteS7StringAsync(S7Area area, ushort dbNumber, int byteOffset, string value, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task WriteS7StringAsync(string address, string value, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);

    Task<string> ReadWStringAsync(S7Area area, ushort dbNumber, int byteOffset, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task<string> ReadWStringAsync(string address, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task WriteWStringAsync(S7Area area, ushort dbNumber, int byteOffset, string value, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);
    Task WriteWStringAsync(string address, string value, int maxLength = S7TypeConverter.MaxS7StringLength, CancellationToken ct = default);

    Task<DateTime> ReadDateAndTimeAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default);
    Task<DateTime> ReadDateAndTimeAsync(string address, CancellationToken ct = default);
    Task WriteDateAndTimeAsync(S7Area area, ushort dbNumber, int byteOffset, DateTime value, CancellationToken ct = default);
    Task WriteDateAndTimeAsync(string address, DateTime value, CancellationToken ct = default);

    Task<TimeSpan> ReadS5TimeAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default);
    Task<TimeSpan> ReadS5TimeAsync(string address, CancellationToken ct = default);
    Task WriteS5TimeAsync(S7Area area, ushort dbNumber, int byteOffset, TimeSpan value, CancellationToken ct = default);
    Task WriteS5TimeAsync(string address, TimeSpan value, CancellationToken ct = default);

    Task<T> ReadStructAsync<T>(IS7StructCodec<T> codec, CancellationToken ct = default);
    Task<T> ReadStructAsync<T>(IS7StructCodec<T> codec, int byteOffset, CancellationToken ct = default);
    Task WriteStructAsync<T>(IS7StructCodec<T> codec, T value, CancellationToken ct = default);
    Task WriteStructAsync<T>(IS7StructCodec<T> codec, int byteOffset, T value, CancellationToken ct = default);
}
