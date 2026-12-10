namespace Kable.Modbus.Data;

using CoreConverter = Kable.Core.Plc.PlcRegisterConverter;

public static partial class PlcRegisterConverter
{
    /// <summary>Reads strict ASCII across the entire supplied field; trims trailing NUL padding only.</summary>
    public static string ReadString(
        ReadOnlySpan<ushort> registers,
        PlcDataOrder order = PlcDataOrder.BigEndian,
        bool trimNullPadding = true) =>
        CoreConverter.ReadString(registers, ToCore(order), trimNullPadding);

    /// <summary>Writes strict ASCII and zero-pads the entire destination. Word order covers the entire field.</summary>
    public static void WriteString(
        ReadOnlySpan<char> value,
        Span<ushort> destination,
        PlcDataOrder order = PlcDataOrder.BigEndian) =>
        CoreConverter.WriteString(value, destination, ToCore(order));
}
