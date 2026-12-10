namespace Kable.SoakRunner;

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Kable.Modbus;
using Kable.Modbus.Slave;

internal static class ModbusTcpSoakRunner
{
    public static async Task RunAsync(SoakOptions options, SoakTelemetry telemetry, CancellationToken ct)
    {
        bool useLoopbackSlave = options.Port == 0;
        ModbusTcpSlave? slave = null;
        if (useLoopbackSlave)
        {
            var store = new InMemoryModbusRegisterStore();
            slave = new ModbusTcpSlave(store, port: 0, listenAddress: IPAddress.Loopback);
            await slave.StartAsync(ct);
        }

        try
        {
            int targetPort = slave?.Port ?? options.Port;
            var masterOptions = new ModbusTcpOptions
            {
                Host = options.Host,
                Port = targetPort,
                DefaultUnitId = 1,
                Timeout = TimeSpan.FromSeconds(3)
            };

            await using var master = new ModbusTcpMaster(masterOptions);
            ushort counter = 0;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!master.IsConnected)
                    {
                        await master.ConnectAsync(ct);
                        telemetry.IncrementReconnect();
                    }

                    counter++;
                    if (useLoopbackSlave)
                    {
                        await master.WriteSingleRegisterAsync(0, counter, ct: ct);
                        ushort[] regs = await master.ReadHoldingRegistersAsync(0, 1, ct: ct);
                        bool coilExpected = (counter & 1) == 1;
                        await master.WriteSingleCoilAsync(0, coilExpected, ct: ct);
                        bool[] coils = await master.ReadCoilsAsync(0, 1, ct: ct);
                        telemetry.AddTx(4);
                        telemetry.AddRx(4);

                        if (regs[0] != counter || coils[0] != coilExpected)
                        {
                            telemetry.IncrementError();
                        }
                    }
                    else
                    {
                        _ = await master.ReadHoldingRegistersAsync(0, 2, ct: ct);
                        telemetry.AddTx();
                        telemetry.AddRx();
                    }

                    await Task.Delay(25, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    telemetry.IncrementError();
                    await Console.Error.WriteLineAsync($"[modbus-tcp] Error: {ex.Message}");
                    try { await Task.Delay(250, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                }
            }
        }
        finally
        {
            if (slave is not null)
            {
                await slave.DisposeAsync();
            }
        }
    }
}
