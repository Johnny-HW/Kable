namespace Kable.Core.Plc;

using System;

/// <summary>Zero-dependency S7 data block struct codec contract shared between generators and S7 protocol drivers.</summary>
public interface IS7StructCodec<T>
{
    ushort DbNumber { get; }

    int ByteLength { get; }

    T ReadFrom(ReadOnlySpan<byte> source);

    void WriteTo(T value, Span<byte> destination);
}
