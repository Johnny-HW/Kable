namespace Kable.Core.Plc;

/// <summary>Order relative to big-endian bytes; WordSwap reverses all words in the value.</summary>
public enum PlcDataOrder
{
    BigEndian = 0,
    ByteSwap = 1,
    WordSwap = 2,
    LittleEndian = 3
}
