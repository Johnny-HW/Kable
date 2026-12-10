namespace Kable.EtherNetIp;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Vendor-agnostic ODVA EtherNet/IP Explicit Messaging client (TCP port 44818).
/// Future Class 1 cyclic Implicit I/O over UDP port 2222 can be layered via <see cref="IEipImplicitIoSeam"/>.
/// </summary>
public interface IEtherNetIpClient : IAsyncDisposable
{
    bool IsConnected { get; }
    bool IsConnectedSessionOpen { get; }
    uint SessionHandle { get; }
    TimeSpan DefaultTimeout { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task OpenConnectedSessionAsync(CancellationToken ct = default);
    Task CloseConnectedSessionAsync(CancellationToken ct = default);
    Task<EtherNetIpIdentity> ListIdentityAsync(CancellationToken ct = default);
    Task<EtherNetIpIdentity> ReadIdentityAsync(CancellationToken ct = default);
    Task<byte[]> GetAttributeSingleAsync(ushort classId, ushort instanceId, ushort attributeId, CancellationToken ct = default);
    Task SetAttributeSingleAsync(ushort classId, ushort instanceId, ushort attributeId, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task<byte[]> ReadAssemblyAsync(ushort instanceId, CancellationToken ct = default);
    Task WriteAssemblyAsync(ushort instanceId, ReadOnlyMemory<byte> data, CancellationToken ct = default);
    Task<T> ReadTagAsync<T>(string tagName, CancellationToken ct = default);
    Task WriteTagAsync<T>(string tagName, T value, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, object?>> ReadTagsAsync(IReadOnlyList<string> tagNames, CancellationToken ct = default);
}

/// <summary>
/// Optional extension seam for ODVA CIP Class 1 Implicit I/O cyclic messaging over UDP port 2222
/// using ForwardOpen (0x54) and ForwardClose (0x4E) connection management over TCP port 44818.
/// </summary>
public interface IEipImplicitIoSeam : IAsyncDisposable
{
    bool IsImplicitIoOpen { get; }
    Task OpenConnectionAsync(ushort oToTAssemblyInstance, ushort tToOAssemblyInstance, TimeSpan rpi, CancellationToken ct = default);
    Task CloseConnectionAsync(CancellationToken ct = default);
}
