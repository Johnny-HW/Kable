namespace Kable.Gem;

using System;
using Kable.Gem.States;
using Kable.Hsms.Secs2;

public sealed partial class GemEngine
{
    private void RegisterHandlers()
    {
        // Stream 1: Equipment Status & Control
        Router.Register(1, 1, _ => HandleS1F1());
        Router.Register(1, 3, msg => _variableHandlers.HandleS1F3(msg.DecodeBody()));
        Router.Register(1, 11, msg => _variableHandlers.HandleS1F11(msg.DecodeBody()));
        Router.Register(1, 13, msg => HandleS1F13(msg.DecodeBody()));
        Router.Register(1, 15, _ => HandleS1F15());
        Router.Register(1, 17, _ => HandleS1F17());

        // Stream 2: Equipment Control & Diagnostics
        Router.Register(2, 13, msg => _variableHandlers.HandleS2F13(msg.DecodeBody()));
        Router.Register(2, 15, msg => _variableHandlers.HandleS2F15(msg.DecodeBody()));
        Router.Register(2, 17, msg => Clock.HandleS2F17(msg.DecodeBody()));
        Router.Register(2, 29, msg => _variableHandlers.HandleS2F29(msg.DecodeBody()));
        Router.Register(2, 31, msg => Clock.HandleS2F31(msg.DecodeBody()));
        Router.Register(2, 33, msg => _eventHandlers.HandleS2F33(msg.DecodeBody()));
        Router.Register(2, 35, msg => _eventHandlers.HandleS2F35(msg.DecodeBody()));
        Router.Register(2, 37, msg => _eventHandlers.HandleS2F37(msg.DecodeBody()));
        Router.Register(2, 41, (msg, ct) => Commands.HandleS2F41Async(msg.DecodeBody(), ct)!);
        Router.Register(2, 43, (msg, ct) => Spooling.HandleS2F43Async(msg, ct));
        Router.Register(2, 45, (msg, ct) => Limits.HandleMessageAsync(msg, ct));
        Router.Register(2, 47, (msg, ct) => Limits.HandleMessageAsync(msg, ct));
        if (_options.Dialect.EnableEnhancedRemoteCommands)
        {
            Router.Register(2, 49, (msg, ct) => Commands.HandleS2F49Async(msg.DecodeBody(), ct)!);
        }

        // Stream 5: Exception Handling (Alarms)
        Router.Register(5, 3, msg => Alarms.HandleS5F3(msg.DecodeBody()));
        Router.Register(5, 5, msg => Alarms.HandleS5F5(msg.DecodeBody()));
        Router.Register(5, 7, msg => Alarms.HandleS5F7(msg.DecodeBody()));

        // Stream 6: Data Collection & Spooling
        Router.Register(6, 15, msg => _eventHandlers.HandleS6F15(msg.DecodeBody()));
        Router.Register(6, 23, (msg, ct) => Spooling.HandleS6F23Async(msg, ct));

        // Stream 7: Process Program Management (Recipes)
        Router.Register(7, 1, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        Router.Register(7, 3, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        Router.Register(7, 5, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        Router.Register(7, 17, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        Router.Register(7, 19, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        if (_options.Dialect.EnableFormattedRecipes)
        {
            Router.Register(7, 23, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
            Router.Register(7, 25, (msg, ct) => Recipes.HandleMessageAsync(msg, ct));
        }

        // Stream 10: Terminal Services
        Router.Register(10, 3, (msg, ct) => Terminal.HandleMessageAsync(msg, ct));
        Router.Register(10, 5, (msg, ct) => Terminal.HandleMessageAsync(msg, ct));
    }

    private SecsItem HandleS1F1()
        => State.IsOnline
            ? SecsItem.L(SecsItem.A(_options.ModelName), SecsItem.A(_options.SoftwareRevision))
            : SecsItem.L();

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

    private SecsItem HandleS1F15()
    {
        _ = State.HostRequestOffline();
        return SecsItem.B(0);
    }

    private SecsItem HandleS1F17()
    {
        if (State.IsOnline)
        {
            return SecsItem.B(2);
        }

        return SecsItem.B(State.HostRequestOnline() ? (byte)0 : (byte)1);
    }
}
