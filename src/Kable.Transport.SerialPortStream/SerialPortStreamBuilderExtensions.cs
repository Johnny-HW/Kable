namespace Kable.Extensions;

using System;
using Kable.Core;
using Kable.Transport.SerialPortStream;
using Kable.Transports;
using RjcpHandshake = RJCP.IO.Ports.Handshake;
using RjcpParity = RJCP.IO.Ports.Parity;
using RjcpSerialError = RJCP.IO.Ports.SerialError;
using RjcpStopBits = RJCP.IO.Ports.StopBits;

public static class SerialPortStreamBuilderExtensions
{
    public static KableClientBuilder<TMessage> UseSerialPortStream<TMessage>(
        this KableClientBuilder<TMessage> builder,
        SerialPortStreamOptions options)
    {
        if (builder is null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        return builder.UseConnectionFactory(new SerialPortStreamConnectionFactory(options));
    }

    public static KableClientBuilder<TMessage> UseSerialPortStream<TMessage>(
        this KableClientBuilder<TMessage> builder,
        string portName,
        int baudRate = 9600,
        RjcpParity parity = RjcpParity.None,
        int dataBits = 8,
        RjcpStopBits stopBits = RjcpStopBits.One)
    {
        if (builder is null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        return builder.UseConnectionFactory(
            new SerialPortStreamConnectionFactory(portName, baudRate, parity, dataBits, stopBits));
    }

    /// <summary>
    /// Creates an <see cref="IConnectionFactory"/> backed by <see cref="RJCP.IO.Ports.SerialPortStream"/>
    /// for direct injection into protocol masters such as <c>ModbusRtuMaster(IConnectionFactory, ModbusRtuOptions)</c>.
    /// </summary>
    public static IConnectionFactory CreateSerialPortStreamFactory(SerialPortStreamOptions options)
        => new SerialPortStreamConnectionFactory(options);

    /// <summary>
    /// Creates an <see cref="IConnectionFactory"/> backed by <see cref="RJCP.IO.Ports.SerialPortStream"/>
    /// from standard <see cref="System.IO.Ports"/> parameters (e.g., <c>ModbusRtuOptions</c>).
    /// </summary>
    public static IConnectionFactory CreateSerialPortStreamFactory(
        string portName,
        int baudRate = 9600,
        System.IO.Ports.Parity parity = System.IO.Ports.Parity.None,
        int dataBits = 8,
        System.IO.Ports.StopBits stopBits = System.IO.Ports.StopBits.One)
        => new SerialPortStreamConnectionFactory(
            portName,
            baudRate,
            MapParity(parity),
            dataBits,
            MapStopBits(stopBits));

    /// <summary>
    /// Converts <see cref="SerialPortOptions"/> into <see cref="SerialPortStreamOptions"/>.
    /// </summary>
    public static SerialPortStreamOptions ToSerialPortStreamOptions(this SerialPortOptions options)
    {
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        return new SerialPortStreamOptions
        {
            PortName = options.PortName,
            BaudRate = options.BaudRate,
            Parity = MapParity(options.Parity),
            DataBits = options.DataBits,
            StopBits = MapStopBits(options.StopBits),
            DtrEnable = options.DtrEnable,
            RtsEnable = options.RtsEnable,
            Handshake = MapHandshake(options.Handshake),
            DiscardBuffersOnOpen = options.DiscardBuffersOnOpen,
            ReadBufferSize = options.ReadBufferSize,
            WriteBufferSize = options.WriteBufferSize,
            ReconnectCooldown = options.ReconnectCooldown,
            AbortOnSerialError = options.AbortOnSerialError,
            OnSerialError = options.OnSerialError is { } callback
                ? err => callback((System.IO.Ports.SerialError)err)
                : null,
            TimeProvider = options.TimeProvider
        };
    }

    private static RjcpParity MapParity(System.IO.Ports.Parity parity) => parity switch
    {
        System.IO.Ports.Parity.None => RjcpParity.None,
        System.IO.Ports.Parity.Odd => RjcpParity.Odd,
        System.IO.Ports.Parity.Even => RjcpParity.Even,
        System.IO.Ports.Parity.Mark => RjcpParity.Mark,
        System.IO.Ports.Parity.Space => RjcpParity.Space,
        _ => throw new ArgumentOutOfRangeException(nameof(parity), parity, "Unsupported parity value.")
    };

    private static RjcpStopBits MapStopBits(System.IO.Ports.StopBits stopBits) => stopBits switch
    {
        System.IO.Ports.StopBits.One => RjcpStopBits.One,
        System.IO.Ports.StopBits.OnePointFive => RjcpStopBits.One5,
        System.IO.Ports.StopBits.Two => RjcpStopBits.Two,
        _ => throw new ArgumentOutOfRangeException(nameof(stopBits), stopBits, "RJCP SerialPortStream does not support StopBits.None.")
    };

    private static RjcpHandshake MapHandshake(System.IO.Ports.Handshake handshake) => handshake switch
    {
        System.IO.Ports.Handshake.None => RjcpHandshake.None,
        System.IO.Ports.Handshake.XOnXOff => RjcpHandshake.XOn,
        System.IO.Ports.Handshake.RequestToSend => RjcpHandshake.Rts,
        System.IO.Ports.Handshake.RequestToSendXOnXOff => RjcpHandshake.RtsXOn,
        _ => throw new ArgumentOutOfRangeException(nameof(handshake), handshake, "Unsupported handshake value.")
    };
}
