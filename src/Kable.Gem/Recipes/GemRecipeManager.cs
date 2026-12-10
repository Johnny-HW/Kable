namespace Kable.Gem.Recipes;

using System;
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
        MaxRecipeSizeBytes = maxRecipeSizeBytes;
        AllowOverwrite = allowOverwrite;
    }

    public IGemRecipeStore Store => _store;
    public long? MaxRecipeSizeBytes { get; }
    public bool AllowOverwrite { get; }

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
}
