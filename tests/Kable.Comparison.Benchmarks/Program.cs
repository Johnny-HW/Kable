namespace Kable.Comparison;
public static class Program
{
    public static Task Main(string[] args) =>
        args.Contains("--faults", StringComparer.Ordinal)
            ? Faults.FaultRunner.RunAsync(args)
            : args.Contains("--modbus", StringComparer.Ordinal)
                ? Modbus.ModbusComparisonRunner.RunAsync(args)
                : Scenarios.ComparisonRunner.RunAsync(args);
}
