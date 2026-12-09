namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// Zero-allocation reader over ODVA Common Packet Format (CPF) item lists.
/// </summary>
internal ref struct CipCpfReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private readonly ushort _itemCount;
    private readonly string _context;
    private int _offset;
    private int _index;

    public CipCpfReader(ReadOnlySpan<byte> buffer, int itemCountOffset, string context)
    {
        _buffer = buffer;
        _itemCount = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(itemCountOffset, 2));
        _offset = itemCountOffset + 2;
        _index = 0;
        _context = context;
    }

    public bool TryReadNext(out CipCpfItemType itemType, out ReadOnlySpan<byte> itemPayload)
    {
        if (_index >= _itemCount)
        {
            itemType = default;
            itemPayload = default;
            return false;
        }

        if (_offset + 4 > _buffer.Length)
        {
            throw new EtherNetIpException($"Truncated CPF item header in {_context} reply.");
        }

        itemType = (CipCpfItemType)BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Slice(_offset, 2));
        ushort itemLength = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Slice(_offset + 2, 2));
        _offset += 4;

        if (_offset + itemLength > _buffer.Length)
        {
            throw new EtherNetIpException($"Truncated CPF item payload in {_context} reply.");
        }

        itemPayload = _buffer.Slice(_offset, itemLength);
        _offset += itemLength;
        _index++;
        return true;
    }
}
