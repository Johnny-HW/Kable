using System;
using Avalonia;
using Avalonia.Threading;

namespace Kable.UI.Avalonia.Services;

internal static class AvaloniaDispatcherHelper
{
    internal static Dispatcher? ResolveDefaultDispatcher(Dispatcher? dispatcher)
    {
        if (dispatcher is not null)
        {
            return dispatcher;
        }

        return Application.Current is not null ? Dispatcher.UIThread : null;
    }

    internal static void DispatchOrRun(Dispatcher? dispatcher, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var target = ResolveDefaultDispatcher(dispatcher);
        if (target is null)
        {
            action();
            return;
        }

        try
        {
            if (target.CheckAccess())
            {
                action();
                return;
            }

            target.Post(action);
        }
        catch (InvalidOperationException)
        {
            action();
        }
    }

    internal static void DispatchAsync(Dispatcher? dispatcher, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var target = ResolveDefaultDispatcher(dispatcher);
        if (target is null)
        {
            action();
            return;
        }

        try
        {
            if (target.CheckAccess())
            {
                action();
                return;
            }

            target.Post(action);
        }
        catch (InvalidOperationException)
        {
            action();
        }
    }
}
