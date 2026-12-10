namespace Kable.Gem300.Host;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// High-level SEMI GEM300 Host simulator composing <see cref="GemHostSimulator"/> with typed E39, E87, E40, and E94 helpers.
/// </summary>
public sealed class Gem300HostSimulator : IAsyncDisposable
{
    private readonly bool _ownsGem;
    private int _disposed;

    public Gem300HostSimulator(HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Gem = new GemHostSimulator(options, logger);
        _ownsGem = true;
        E87 = new Gem300E87HostClient(Gem);
        E39 = new Gem300E39HostClient(Gem);
        E40 = new Gem300E40HostClient(Gem, E39);
    }

    public Gem300HostSimulator(IHsmsClient client, bool ownsClient = false, ILogger<GemHostSimulator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        Gem = new GemHostSimulator(client, ownsClient, logger);
        _ownsGem = true;
        E87 = new Gem300E87HostClient(Gem);
        E39 = new Gem300E39HostClient(Gem);
        E40 = new Gem300E40HostClient(Gem, E39);
    }

    public Gem300HostSimulator(GemHostSimulator gemHost, bool ownsHost = false)
    {
        Gem = gemHost ?? throw new ArgumentNullException(nameof(gemHost));
        _ownsGem = ownsHost;
        E87 = new Gem300E87HostClient(Gem);
        E39 = new Gem300E39HostClient(Gem);
        E40 = new Gem300E40HostClient(Gem, E39);
    }

    public GemHostSimulator Gem { get; }
    public Gem300E87HostClient E87 { get; }
    public Gem300E39HostClient E39 { get; }
    public Gem300E40HostClient E40 { get; }

    public IHsmsClient Client => Gem.Client;
    public bool IsConnected => Gem.IsConnected;
    public bool IsSelected => Gem.IsSelected;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.ConnectAsync(ct);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.DisconnectAsync(ct);
    }

    public Task LinktestAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.LinktestAsync(ct);
    }

    public Task<HsmsMessage?> SendRawAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return Gem.SendRawAsync(stream, function, body, replyExpected, ct);
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes GemHostSimulator only when owned by this Gem300HostSimulator instance.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_ownsGem)
        {
            await Gem.DisposeAsync().ConfigureAwait(false);
        }
    }
}
