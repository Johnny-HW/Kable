namespace Kable.Melsec;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Melsec.Protocol;

public sealed partial class MelsecPlcClient
{
    public Task<ushort[]> ReadWordsAsync(string address, int count, CancellationToken ct = default)
    {
        var parsed = MelsecDeviceAddress.Parse(address);
        return ReadWordsAsync(parsed.Device, parsed.HeadDeviceNo, count, ct);
    }

    public Task WriteWordsAsync(string address, ushort[] values, CancellationToken ct = default)
    {
        var parsed = MelsecDeviceAddress.Parse(address);
        return WriteWordsAsync(parsed.Device, parsed.HeadDeviceNo, values, ct);
    }

    public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken ct = default)
    {
        var parsed = MelsecDeviceAddress.Parse(address);
        return ReadBitsAsync(parsed.Device, parsed.HeadDeviceNo, count, ct);
    }

    public Task WriteBitsAsync(string address, bool[] values, CancellationToken ct = default)
    {
        var parsed = MelsecDeviceAddress.Parse(address);
        return WriteBitsAsync(parsed.Device, parsed.HeadDeviceNo, values, ct);
    }

    /// <summary>
    /// 지정된 비트 디바이스에서 count 개수만큼의 bool 값을 MaxBitsPerFrame 단위로 자동 청킹하여 읽어옵니다.
    /// </summary>
    public async Task<bool[]> ReadBitsAsync(MelsecDeviceCode device, int headDeviceNo, int count, CancellationToken ct = default)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Bit count must be positive.");
        }

        if (MaxBitsPerFrame == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBitsPerFrame), "MaxBitsPerFrame must be at least 1.");
        }

        if (headDeviceNo < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "Head device number cannot be negative.");
        }

        var session = RequireSession();
        bool[] bits = new bool[count];
        int offset = 0;
        int currentHead = headDeviceNo;

        while (offset < count)
        {
            ushort chunkCount = (ushort)Math.Min(MaxBitsPerFrame, count - offset);
            var request = Slmp3EFrame.CreateReadDeviceRequest(
                device: device,
                headDeviceNo: currentHead,
                devicePoints: chunkCount,
                isBitAccess: true,
                networkNo: NetworkNo,
                pcNo: PcNo,
                frameType: FrameType,
                series: Series,
                serialNo: NextSerialNo());

            var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ValidateResponseSuccess(response);

            bool[] chunkBits = SlmpFrameCodecHelper.UnpackBits(response.Data.Span, chunkCount);
            chunkBits.CopyTo(bits.AsSpan(offset));

            offset += chunkCount;
            currentHead = checked(currentHead + chunkCount);
        }

        return bits;
    }

    /// <summary>
    /// 지정된 비트 디바이스에 values 배열을 MaxBitsPerFrame 단위로 자동 청킹하여 일괄 기록합니다.
    /// </summary>
    public async Task WriteBitsAsync(MelsecDeviceCode device, int headDeviceNo, bool[] values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(values), "Bit count must be positive.");
        }

        if (MaxBitsPerFrame == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBitsPerFrame), "MaxBitsPerFrame must be at least 1.");
        }

        if (headDeviceNo < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "Head device number cannot be negative.");
        }

        var session = RequireSession();
        int offset = 0;
        int currentHead = headDeviceNo;

        while (offset < values.Length)
        {
            ushort chunkCount = (ushort)Math.Min(MaxBitsPerFrame, values.Length - offset);
            var request = Slmp3EFrame.CreateWriteBitsRequest(
                device: device,
                headDeviceNo: currentHead,
                values: values.AsSpan(offset, chunkCount),
                networkNo: NetworkNo,
                pcNo: PcNo,
                frameType: FrameType,
                series: Series,
                serialNo: NextSerialNo());

            var response = await session.RequestAsync<Slmp3EFrame>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ValidateWriteAck(response);

            offset += chunkCount;
            currentHead = checked(currentHead + chunkCount);
        }
    }
}
