namespace Kable.UI.Wpf.Services;

using System;
using System.Windows.Threading;

internal static class WpfDispatcherExtensions
{
    internal static void DispatchOrRun(this Dispatcher dispatcher, Action action)
    {
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        var operation = dispatcher.BeginInvoke(action);
        ObserveOperation(operation);
    }

    internal static void DispatchAsync(this Dispatcher dispatcher, Action action)
    {
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        var operation = dispatcher.BeginInvoke(action);
        ObserveOperation(operation);
    }

    private static void ObserveOperation(DispatcherOperation operation)
    {
        _ = operation.Status;
    }
}
