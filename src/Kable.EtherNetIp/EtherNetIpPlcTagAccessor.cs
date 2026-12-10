namespace Kable.EtherNetIp;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Exceptions;

/// <summary>
/// Non-throwing <see cref="IPlcTagAccessor"/> implementation backed by <see cref="IEtherNetIpClient"/>.
/// </summary>
public sealed class EtherNetIpPlcTagAccessor : IPlcTagAccessor
{
    private readonly IEtherNetIpClient _client;

    public EtherNetIpPlcTagAccessor(IEtherNetIpClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<T>.Fail("CANCELED", "Operation canceled.");
        }

        try
        {
            T value = await _client.ReadTagAsync<T>(address, ct).ConfigureAwait(false);
            return PlcReadResult<T>.Ok(value);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<T>.Fail("CANCELED", ex.Message, ex);
        }
        catch (DeviceTimeoutException ex)
        {
            return PlcReadResult<T>.Fail("EIP_TIMEOUT", ex.Message, ex);
        }
        catch (EtherNetIpException ex)
        {
            return PlcReadResult<T>.Fail(FormatCipCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<T>.Fail("EIP_FAULT", ex.Message, ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PlcReadResult<T>.Fail("EIP_ERROR", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", "Operation canceled.");
        }

        if (length <= 0)
        {
            return PlcReadResult<byte[]>.Fail("INVALID_LENGTH", "Requested byte length must be positive.");
        }

        try
        {
            byte[] raw = await _client.ReadTagAsync<byte[]>(address, ct).ConfigureAwait(false);
            if (raw.Length > length)
            {
                var trimmed = new byte[length];
                Buffer.BlockCopy(raw, 0, trimmed, 0, length);
                return PlcReadResult<byte[]>.Ok(trimmed);
            }

            return PlcReadResult<byte[]>.Ok(raw);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", ex.Message, ex);
        }
        catch (DeviceTimeoutException ex)
        {
            return PlcReadResult<byte[]>.Fail("EIP_TIMEOUT", ex.Message, ex);
        }
        catch (EtherNetIpException ex)
        {
            return PlcReadResult<byte[]>.Fail(FormatCipCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<byte[]>.Fail("EIP_FAULT", ex.Message, ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PlcReadResult<byte[]>.Fail("EIP_ERROR", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<bool>.Fail("CANCELED", "Operation canceled.");
        }

        try
        {
            await _client.WriteTagAsync(address, value, ct).ConfigureAwait(false);
            return PlcReadResult<bool>.Ok(true);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<bool>.Fail("CANCELED", ex.Message, ex);
        }
        catch (DeviceTimeoutException ex)
        {
            return PlcReadResult<bool>.Fail("EIP_TIMEOUT", ex.Message, ex);
        }
        catch (EtherNetIpException ex)
        {
            return PlcReadResult<bool>.Fail(FormatCipCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<bool>.Fail("EIP_FAULT", ex.Message, ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return PlcReadResult<bool>.Fail("EIP_ERROR", ex.Message, ex);
        }
    }

    private static string FormatCipCode(EtherNetIpException ex)
        => ex.CipGeneralStatus != 0 ? $"CIP_0x{ex.CipGeneralStatus:X2}" : "EIP_ERROR";
}
