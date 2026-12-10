namespace Kable.Testing.Faults;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public enum FaultDirection
{
    Outbound = 0,
    Inbound = 1
}

public delegate ValueTask FaultForwardDelegate(ReadOnlyMemory<byte> payload, CancellationToken ct);

public interface IFaultPlan
{
    ValueTask OnBytesAsync(
        FaultDirection direction,
        ReadOnlyMemory<byte> payload,
        PipeWriter destination,
        FaultForwardDelegate next,
        CancellationToken ct);

    ValueTask OnCompleteAsync(
        FaultDirection direction,
        PipeWriter destination,
        CancellationToken ct);
}

internal sealed class FaultTerminatedException : Exception
{
    public FaultTerminatedException(string message) : base(message) { }
}

public sealed class FaultInjectionConnectionFactory : IConnectionFactory
{
    private readonly Func<FaultInjectionConnectionContext> _factory;

    public FaultInjectionConnectionFactory(FaultInjectionConnectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _factory = () => context;
    }

    public FaultInjectionConnectionFactory(Func<FaultInjectionConnectionContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return new ValueTask<IConnectionContext>(_factory());
    }
}
