namespace Kable.Gem.Legacy;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles legacy 200mm SEMI E5/E30 messages: S1F5/S1F6 (Formatted Status),
/// S6F3/S6F4 (Discrete Variable Data Send), and S6F9/S6F10 (Formatted Variable Send).
/// </summary>
public sealed class GemLegacyHandlers
{
    private readonly Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> _sendMessageAsync;
    private readonly Func<GemDialectOptions> _dialectProvider;
    private Func<byte, SecsItem>? _formattedStatusProvider;
    private int _nextDataId;

    public GemLegacyHandlers(
        Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> sendMessageAsync,
        Func<GemDialectOptions>? dialectProvider = null)
    {
        _sendMessageAsync = sendMessageAsync ?? throw new ArgumentNullException(nameof(sendMessageAsync));
        _dialectProvider = dialectProvider ?? CreateDefaultDialect;
    }

    public GemLegacyHandlers(IGemTransport transport, GemDialectOptions? dialect = null)
        : this(
            CreateTransportSender(transport ?? throw new ArgumentNullException(nameof(transport))),
            () => dialect ?? new GemDialectOptions())
    {
    }

    /// <summary>
    /// Registers the provider invoked by S1F5 (<see cref="HandleS1F5"/>) for a given <c>SFCD</c>.
    /// </summary>
    public void RegisterFormattedStatusProvider(Func<byte, SecsItem> provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Volatile.Write(ref _formattedStatusProvider, provider);
    }

    /// <summary>
    /// Clears any previously registered S1F5 formatted status provider.
    /// </summary>
    public void ClearFormattedStatusProvider() => Volatile.Write(ref _formattedStatusProvider, null);

    /// <summary>
    /// Handles S1F5 (Formatted Status Request) accepting 1-byte <c>Binary</c> or <c>U1</c> <c>SFCD</c>
    /// and returns S1F6 formatted status data (defaulting to an empty <c>List</c>).
    /// </summary>
    public SecsItem HandleS1F5(SecsItem? body)
    {
        if (body is null || body.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1))
        {
            throw new FormatException(
                $"S1F5 SFCD must be a 1-byte Binary or U1 item, but received {body?.Format.ToString() ?? "null"}.");
        }

        ReadOnlySpan<byte> bytes = body.GetBytes();
        if (bytes.Length != 1)
        {
            throw new FormatException($"S1F5 SFCD must contain exactly 1 byte, but received {bytes.Length}.");
        }

        byte sfcd = bytes[0];
        Func<byte, SecsItem>? provider = Volatile.Read(ref _formattedStatusProvider);
        return provider?.Invoke(sfcd) ?? SecsItem.L();
    }

    /// <summary>
    /// Builds an S6F3 body: <c>&lt;L,3 &lt;U4 DATAID&gt; &lt;CEID&gt; &lt;L [[DSID, [DV...]], ...]&gt;&gt;</c>.
    /// </summary>
    public SecsItem BuildS6F3Body(GemId ceid, IReadOnlyList<GemDiscreteDataSet> dataSets)
    {
        ArgumentNullException.ThrowIfNull(dataSets);
        GemIdFormat idFormat = GetDialect().IdFormat;
        uint dataId = NextDataId();

        SecsItem[] dsItems = new SecsItem[dataSets.Count];
        for (int i = 0; i < dataSets.Count; i++)
        {
            GemDiscreteDataSet ds = dataSets[i]
                ?? throw new ArgumentNullException(nameof(dataSets), $"DataSet element at index {i} is null.");
            if (ds.Values is null)
            {
                throw new ArgumentNullException(nameof(dataSets), $"DataSet Values at index {i} is null.");
            }

            dsItems[i] = SecsItem.L(
                GemIdCodec.Encode(ds.Dsid, idFormat),
                SecsItem.List(ds.Values));
        }

        return SecsItem.L(
            SecsItem.U4(dataId),
            GemIdCodec.Encode(ceid, idFormat),
            SecsItem.L(dsItems));
    }

    /// <summary>
    /// Sends an S6F3 Discrete Variable Data Send primary message using the configured transport/spool sender.
    /// </summary>
    public async Task<bool> SendDiscreteVariableDataAsync(
        GemId ceid,
        IReadOnlyList<GemDiscreteDataSet> dataSets,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem body = BuildS6F3Body(ceid, dataSets);
        return await _sendMessageAsync(6, 3, body, replyExpected, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds an S6F9 body: <c>&lt;L,4 &lt;B PFCD&gt; &lt;U4 DATAID&gt; &lt;CEID&gt; &lt;L [DS...]&gt;&gt;</c>.
    /// </summary>
    public SecsItem BuildS6F9Body(byte pfcd, GemId ceid, IReadOnlyList<SecsItem> dataSets)
    {
        ArgumentNullException.ThrowIfNull(dataSets);
        GemIdFormat idFormat = GetDialect().IdFormat;
        uint dataId = NextDataId();

        return SecsItem.L(
            SecsItem.B(pfcd),
            SecsItem.U4(dataId),
            GemIdCodec.Encode(ceid, idFormat),
            SecsItem.List(dataSets));
    }

    /// <summary>
    /// Sends an S6F9 Formatted Variable Send primary message using the configured transport/spool sender.
    /// </summary>
    public async Task<bool> SendFormattedVariableDataAsync(
        byte pfcd,
        GemId ceid,
        IReadOnlyList<SecsItem> dataSets,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem body = BuildS6F9Body(pfcd, ceid, dataSets);
        return await _sendMessageAsync(6, 9, body, replyExpected, ct).ConfigureAwait(false);
    }

    private GemDialectOptions GetDialect() => _dialectProvider() ?? new GemDialectOptions();

    private static GemDialectOptions CreateDefaultDialect() => new();

    private uint NextDataId() => unchecked((uint)Interlocked.Increment(ref _nextDataId));

    private static Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> CreateTransportSender(
        IGemTransport transport)
        => async (stream, function, body, replyExpected, ct) =>
        {
            _ = await transport.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
            return true;
        };
}
