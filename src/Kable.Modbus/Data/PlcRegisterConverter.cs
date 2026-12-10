namespace Kable.Modbus.Data;

using CoreConverter = Kable.Core.Plc.PlcRegisterConverter;
using CoreOrder = Kable.Core.Plc.PlcDataOrder;

/// <summary>Converts numeric register values without allocating; forwards to <see cref="Kable.Core.Plc.PlcRegisterConverter"/>.</summary>
public static partial class PlcRegisterConverter
{
    public static uint ReadUInt32(ReadOnlySpan<ushort> registers, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.ReadUInt32(registers, ToCore(order));

    public static int ReadInt32(ReadOnlySpan<ushort> registers, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.ReadInt32(registers, ToCore(order));

    public static float ReadSingle(ReadOnlySpan<ushort> registers, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.ReadSingle(registers, ToCore(order));

    public static double ReadDouble(ReadOnlySpan<ushort> registers, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.ReadDouble(registers, ToCore(order));

    public static void WriteUInt32(uint value, Span<ushort> destination, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.WriteUInt32(value, destination, ToCore(order));

    public static void WriteInt32(int value, Span<ushort> destination, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.WriteInt32(value, destination, ToCore(order));

    public static void WriteSingle(float value, Span<ushort> destination, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.WriteSingle(value, destination, ToCore(order));

    public static void WriteDouble(double value, Span<ushort> destination, PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.WriteDouble(value, destination, ToCore(order));

    internal static CoreOrder ToCore(PlcDataOrder order) => order switch
    {
        PlcDataOrder.BigEndian => CoreOrder.BigEndian,
        PlcDataOrder.ByteSwap => CoreOrder.ByteSwap,
        PlcDataOrder.WordSwap => CoreOrder.WordSwap,
        PlcDataOrder.LittleEndian => CoreOrder.LittleEndian,
        _ => throw new ArgumentOutOfRangeException(nameof(order), order, "Unsupported PLC data order.")
    };
}
