namespace Kable.Gem.Recipes;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles SEMI E30 Stream 7 process program (recipe) transfers, directory queries, and deletions.
/// </summary>
public sealed partial class GemRecipeManager
{
    private readonly IGemRecipeStore _store;
    private readonly GemOptions _options;
    private readonly GemRecipeInitiator _initiator;

    public GemRecipeManager(IGemRecipeStore store)
        : this(store, new GemOptions(), maxRecipeSizeBytes: null, allowOverwrite: true)
    {
    }

    public GemRecipeManager(
        IGemRecipeStore store,
        long? maxRecipeSizeBytes,
        bool allowOverwrite = true)
        : this(store, new GemOptions(), maxRecipeSizeBytes, allowOverwrite)
    {
    }

    public GemRecipeManager(
        IGemRecipeStore store,
        GemOptions options,
        long? maxRecipeSizeBytes = null,
        bool allowOverwrite = true)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        if (maxRecipeSizeBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRecipeSizeBytes), "Max recipe size must be positive when specified.");
        }

        _store = store;
        _options = options;
        _initiator = new GemRecipeInitiator(store, maxRecipeSizeBytes, allowOverwrite);
        MaxRecipeSizeBytes = maxRecipeSizeBytes;
        AllowOverwrite = allowOverwrite;
    }

    public IGemRecipeStore Store => _store;
    public long? MaxRecipeSizeBytes { get; }
    public bool AllowOverwrite { get; }

    public Task<GemRecipeTransferResult> UploadRecipeToHostAsync(
        IGemTransport transport,
        string ppid,
        bool sendInquire = true,
        CancellationToken ct = default)
        => _initiator.UploadRecipeToHostAsync(transport, ppid, sendInquire, ct);

    public Task<GemRecipeDownloadResult> DownloadRecipeFromHostAsync(
        IGemTransport transport,
        string ppid,
        bool saveToStore = true,
        CancellationToken ct = default)
        => _initiator.DownloadRecipeFromHostAsync(transport, ppid, saveToStore, ct);

    public Task<SecsItem?> HandleMessageAsync(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        if (message.Header.Stream != 7)
        {
            throw new NotSupportedException($"GemRecipeManager only handles Stream 7 messages, received S{message.Header.Stream}F{message.Header.Function}.");
        }

        SecsItem? body;
        try
        {
            body = message.DecodeBody();
        }
        catch (ProtocolViolationException ex)
        {
            throw new FormatException("Malformed SECS-II body in Stream 7 message.", ex);
        }

        return DispatchFunctionAsync(message.Header.Function, body, ct);
    }

    private async Task<SecsItem?> DispatchFunctionAsync(byte function, SecsItem? body, CancellationToken ct)
    {
        return function switch
        {
            1 => await HandleS7F1Async(body, ct).ConfigureAwait(false),
            3 => await HandleS7F3Async(body, ct).ConfigureAwait(false),
            5 => await HandleS7F5Async(body, ct).ConfigureAwait(false),
            17 => await HandleS7F17Async(body, ct).ConfigureAwait(false),
            19 => await HandleS7F19Async(body, ct).ConfigureAwait(false),
            23 => await HandleS7F23Async(body, ct).ConfigureAwait(false),
            25 => await HandleS7F25Async(body, ct).ConfigureAwait(false),
            _ => throw new NotSupportedException($"Unsupported Stream 7 function: S7F{function}.")
        };
    }

    private static SecsItem RequireItem(SecsItem? body, string context)
        => body ?? throw new FormatException($"{context} requires a SECS-II body.");

    internal static SecsItem RequireList(SecsItem? item, int minCount, string context)
    {
        if (item is null || item.Format != SecsItemFormat.List || item.Count < minCount)
        {
            throw new FormatException($"{context} requires a SECS-II List with at least {minCount} item(s).");
        }

        return item;
    }

    internal static string ReadString(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} must be ASCII or JIS-8.");
        }

        return item.GetString();
    }

    private static string ReadCcode(SecsItem item) => item.Format switch
    {
        SecsItemFormat.Ascii or SecsItemFormat.Jis8 => item.GetString(),
        SecsItemFormat.U1 => item.GetU1().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.U2 => item.GetU2().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.U4 => item.GetU4().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I1 => item.GetI1().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I2 => item.GetI2().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I4 => item.GetI4().ToString(CultureInfo.InvariantCulture),
        _ => throw new FormatException($"Unsupported CCODE format {item.Format}.")
    };

    internal static ReadOnlyMemory<byte> ReadBodyMemory(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1 or SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} must be Binary, U1, ASCII, or JIS-8.");
        }

        return item.GetMemory();
    }

    private static long ReadNonNegativeLength(SecsItem item, string context)
    {
        long value = item.Format switch
        {
            SecsItemFormat.U1 => item.GetU1(),
            SecsItemFormat.U2 => item.GetU2(),
            SecsItemFormat.U4 => item.GetU4(),
            SecsItemFormat.U8 => checked((long)item.GetU8()),
            SecsItemFormat.I1 => item.GetI1(),
            SecsItemFormat.I2 => item.GetI2(),
            SecsItemFormat.I4 => item.GetI4(),
            SecsItemFormat.I8 => item.GetI8(),
            _ => throw new FormatException($"{context} must be an integer SECS-II item.")
        };

        if (value < 0)
        {
            throw new FormatException($"{context} cannot be negative.");
        }

        return value;
    }
}
