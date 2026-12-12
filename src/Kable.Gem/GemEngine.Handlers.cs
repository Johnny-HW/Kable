namespace Kable.Gem;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Routing;
using Kable.Gem.States;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

public sealed partial class GemEngine
{
    private bool EnableEnhancedRemoteCommands => _options.Dialect.EnableEnhancedRemoteCommands;

    private bool EnableFormattedRecipes => _options.Dialect.EnableFormattedRecipes;

    private bool EnableFdcTrace => _options.Dialect.EnableFdcTrace;

    private bool EnableLegacyMessages => _options.Dialect.EnableLegacyMessages;

    private void RegisterHandlers() => RegisterGeneratedHandlers(Router);

    // Stream 1: Equipment Status & Control
    [GemHandler(1, 1)]
    private SecsItem HandleS1F1()
        => State.IsOnline
            ? SecsItem.L(SecsItem.A(_options.ModelName), SecsItem.A(_options.SoftwareRevision))
            : SecsItem.L();

    [GemHandler(1, 3)]
    private SecsItem HandleS1F3(SecsItem? body) => _variableHandlers.HandleS1F3(body);

    [GemHandler(1, 5, GuardProperty = nameof(EnableLegacyMessages))]
    private SecsItem HandleS1F5(SecsItem? body) => Legacy.HandleS1F5(body);

    [GemHandler(1, 11)]
    private SecsItem HandleS1F11(SecsItem? body) => _variableHandlers.HandleS1F11(body);

    [GemHandler(1, 21)]
    private SecsItem HandleS1F21(SecsItem? body) => _variableHandlers.HandleS1F21(body);

    [GemHandler(1, 23)]
    private SecsItem HandleS1F23(SecsItem? body) => _eventHandlers.HandleS1F23(body);

    [GemHandler(1, 13)]
    private SecsItem HandleS1F13(SecsItem? body)
    {
        if (body is not null && body.Format != SecsItemFormat.List)
        {
            throw new FormatException("S1F13 body must be a List.");
        }

        byte commAck = 1;
        if (State.CommState != GemCommState.Disabled)
        {
            State.EstablishComm();
            CancelEstablishCommLoop();
            commAck = 0;
        }

        return SecsItem.L(
            SecsItem.B(commAck),
            SecsItem.L(SecsItem.A(_options.ModelName), SecsItem.A(_options.SoftwareRevision)));
    }

    [GemHandler(1, 15)]
    private SecsItem HandleS1F15()
    {
        _ = State.HostRequestOffline();
        return SecsItem.B(0);
    }

    [GemHandler(1, 17)]
    private SecsItem HandleS1F17()
    {
        if (State.IsOnline)
        {
            return SecsItem.B(2);
        }

        return SecsItem.B(State.HostRequestOnline() ? (byte)0 : (byte)1);
    }

    // Stream 2: Equipment Control & Diagnostics
    [GemHandler(2, 13)]
    private SecsItem HandleS2F13(SecsItem? body) => _variableHandlers.HandleS2F13(body);

    [GemHandler(2, 15)]
    private SecsItem HandleS2F15(SecsItem? body) => _variableHandlers.HandleS2F15(body);

    [GemHandler(2, 17)]
    private SecsItem HandleS2F17(SecsItem? body) => Clock.HandleS2F17(body);

    [GemHandler(2, 21, GuardProperty = nameof(EnableLegacyMessages))]
    private Task<SecsItem> HandleS2F21Async(SecsItem? body, CancellationToken ct)
        => Commands.HandleS2F21Async(body, ct);

    [GemHandler(2, 23, GuardProperty = nameof(EnableFdcTrace))]
    private SecsItem HandleS2F23(SecsItem? body) => _traceHandlers.HandleS2F23(body);

    [GemHandler(2, 25)]
    private SecsItem HandleS2F25(SecsItem? body) => _diagnosticHandlers.HandleS2F25(body);

    [GemHandler(2, 29)]
    private SecsItem HandleS2F29(SecsItem? body) => _variableHandlers.HandleS2F29(body);

    [GemHandler(2, 31)]
    private SecsItem HandleS2F31(SecsItem? body) => Clock.HandleS2F31(body);

    [GemHandler(2, 33)]
    private SecsItem HandleS2F33(SecsItem? body) => _eventHandlers.HandleS2F33(body);

    [GemHandler(2, 35)]
    private SecsItem HandleS2F35(SecsItem? body) => _eventHandlers.HandleS2F35(body);

    [GemHandler(2, 37)]
    private SecsItem HandleS2F37(SecsItem? body) => _eventHandlers.HandleS2F37(body);

    [GemHandler(2, 39)]
    private SecsItem HandleS2F39(SecsItem? body) => _diagnosticHandlers.HandleS2F39(body);

    [GemHandler(2, 41)]
    private Task<SecsItem> HandleS2F41Async(SecsItem? body, CancellationToken ct)
        => Commands.HandleS2F41Async(body, ct);

    [GemHandler(2, 43)]
    private Task<SecsItem?> HandleS2F43Async(HsmsMessage msg, CancellationToken ct)
        => Spooling.HandleS2F43Async(msg, ct);

    [GemHandler(2, 45)]
    [GemHandler(2, 47)]
    private Task<SecsItem?> HandleLimitsMessageAsync(HsmsMessage msg, CancellationToken ct)
        => Limits.HandleMessageAsync(msg, ct);

    [GemHandler(2, 49, GuardProperty = nameof(EnableEnhancedRemoteCommands))]
    private Task<SecsItem> HandleS2F49Async(SecsItem? body, CancellationToken ct)
        => Commands.HandleS2F49Async(body, ct);

    // Stream 5: Exception Handling (Alarms)
    [GemHandler(5, 3)]
    private SecsItem HandleS5F3(SecsItem? body) => Alarms.HandleS5F3(body);

    [GemHandler(5, 5)]
    private SecsItem HandleS5F5(SecsItem? body) => Alarms.HandleS5F5(body);

    [GemHandler(5, 7)]
    private SecsItem HandleS5F7(SecsItem? body) => Alarms.HandleS5F7(body);

    // Stream 6: Data Collection & Spooling
    [GemHandler(6, 15)]
    private SecsItem HandleS6F15(SecsItem? body) => _eventHandlers.HandleS6F15(body);

    [GemHandler(6, 17)]
    private SecsItem HandleS6F17(SecsItem? body) => _eventHandlers.HandleS6F17(body);

    [GemHandler(6, 19)]
    private SecsItem HandleS6F19(SecsItem? body) => _eventHandlers.HandleS6F19(body);

    [GemHandler(6, 21)]
    private SecsItem HandleS6F21(SecsItem? body) => _eventHandlers.HandleS6F21(body);

    [GemHandler(6, 23)]
    private Task<SecsItem?> HandleS6F23Async(HsmsMessage msg, CancellationToken ct)
        => Spooling.HandleS6F23Async(msg, ct);

    // Stream 7: Process Program Management (Recipes)
    [GemHandler(7, 1)]
    [GemHandler(7, 3)]
    [GemHandler(7, 5)]
    [GemHandler(7, 17)]
    [GemHandler(7, 19)]
    [GemHandler(7, 23, GuardProperty = nameof(EnableFormattedRecipes))]
    [GemHandler(7, 25, GuardProperty = nameof(EnableFormattedRecipes))]
    private Task<SecsItem?> HandleRecipeMessageAsync(HsmsMessage msg, CancellationToken ct)
        => Recipes.HandleMessageAsync(msg, ct);

    // Stream 10: Terminal Services
    [GemHandler(10, 3)]
    [GemHandler(10, 5)]
    private Task<SecsItem?> HandleTerminalMessageAsync(HsmsMessage msg, CancellationToken ct)
        => Terminal.HandleMessageAsync(msg, ct);
}
