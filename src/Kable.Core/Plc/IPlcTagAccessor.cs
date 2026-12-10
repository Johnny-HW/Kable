namespace Kable.Core.Plc;

using System.Threading;
using System.Threading.Tasks;

/// <summary>Device-agnostic non-throwing polling contract for PLC tag reads and writes.</summary>
public interface IPlcTagAccessor
{
    Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default);

    Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default);

    Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default);
}
