namespace Kable.Gem.Commands;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Routes SEMI E30 host remote commands (S2F41/S2F42 and S2F49/S2F50) to registered async handlers.
/// </summary>
public sealed class GemRemoteCommandRouter
{
    private readonly ConcurrentDictionary<string, Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>>> _handlers =
        new(StringComparer.Ordinal);

    public void RegisterHandler(
        string command,
        Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>> handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[command] = handler;
    }

    public bool UnregisterHandler(string command)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        return _handlers.TryRemove(command, out _);
    }

    public bool HasHandler(string command)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        return _handlers.ContainsKey(command);
    }

    public async Task<GemRemoteCommandResult> ExecuteAsync(GemRemoteCommandRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_handlers.TryGetValue(request.Command, out var handler))
        {
            return new GemRemoteCommandResult(GemHcack.InvalidCommand);
        }

        return await handler(request, ct).ConfigureAwait(false);
    }

    /// <summary>Handles S2F41 (Host Command Send) and returns S2F42 reply body.</summary>
    public async Task<SecsItem> HandleS2F41Async(SecsItem? body, CancellationToken ct = default)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F41 body must be a 2-item List <RCMD, Parameters>.");
        }

        string command = ReadAsciiOrThrow(body[0], "S2F41 RCMD");
        Dictionary<string, SecsItem> parameters = ParseParameters(body[1], "S2F41");

        var request = new GemRemoteCommandRequest(command, parameters);
        GemRemoteCommandResult result = await ExecuteAsync(request, ct).ConfigureAwait(false);
        return BuildAckBody(result);
    }

    /// <summary>Handles S2F49 (Enhanced Remote Command) and returns S2F50 reply body.</summary>
    public async Task<SecsItem> HandleS2F49Async(SecsItem? body, CancellationToken ct = default)
    {
        if (body is null || body.Format != SecsItemFormat.List || (body.Count != 4 && body.Count != 5))
        {
            throw new FormatException("S2F49 body must be a 4-item or 5-item List.");
        }

        _ = GemVariableHandlers.ReadUintOrThrow(body[0], "S2F49 DATAID");
        string objectSpec = ReadAsciiOrThrow(body[1], "S2F49 OBJSPEC");
        string? objectType = body.Count == 5 ? ReadAsciiOrThrow(body[2], "S2F49 OBJTYPE") : null;
        string command = ReadAsciiOrThrow(body[body.Count == 5 ? 3 : 2], "S2F49 RCMD");
        Dictionary<string, SecsItem> parameters = ParseParameters(body[body.Count == 5 ? 4 : 3], "S2F49");

        var request = new GemRemoteCommandRequest(command, parameters, objectSpec, objectType);
        GemRemoteCommandResult result = await ExecuteAsync(request, ct).ConfigureAwait(false);
        return BuildAckBody(result);
    }

    /// <summary>Builds an S2F42/S2F50 acknowledge body: &lt;L,2 &lt;B HCACK&gt; &lt;L parameterAcks&gt;&gt;.</summary>
    public static SecsItem BuildAckBody(GemRemoteCommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        IReadOnlyList<GemRemoteCommandParameterAck>? errors = result.ParameterErrors;
        if (errors is null || errors.Count == 0)
        {
            return SecsItem.L(SecsItem.B((byte)result.Hcack), SecsItem.L());
        }

        SecsItem[] ackItems = new SecsItem[errors.Count];
        for (int i = 0; i < errors.Count; i++)
        {
            GemRemoteCommandParameterAck err = errors[i];
            ackItems[i] = SecsItem.L(SecsItem.A(err.ParameterName), SecsItem.B(err.Cpack));
        }

        return SecsItem.L(SecsItem.B((byte)result.Hcack), SecsItem.L(ackItems));
    }

    private static Dictionary<string, SecsItem> ParseParameters(SecsItem listItem, string context)
    {
        if (listItem.Format != SecsItemFormat.List)
        {
            throw new FormatException($"{context} parameters must be a List.");
        }

        var parameters = new Dictionary<string, SecsItem>(listItem.Count, StringComparer.Ordinal);
        for (int i = 0; i < listItem.Count; i++)
        {
            SecsItem pair = listItem[i];
            if (pair.Format != SecsItemFormat.List || pair.Count != 2)
            {
                throw new FormatException($"{context} parameter entry must be a 2-item List <CPNAME, CPVAL>.");
            }

            string cpName = ReadAsciiOrThrow(pair[0], $"{context} CPNAME");
            parameters[cpName] = pair[1];
        }

        return parameters;
    }

    private static string ReadAsciiOrThrow(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} expected an ASCII item but received {item.Format}.");
        }

        return item.GetString();
    }
}
