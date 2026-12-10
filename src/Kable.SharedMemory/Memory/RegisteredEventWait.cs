namespace Kable.SharedMemory.Memory;

using System.Threading;
using System.Threading.Tasks;

internal static class RegisteredEventWait
{
    internal static async Task<bool> WaitAsync(WaitHandle handle, int timeoutMs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(handle,
            static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut),
            completion, timeoutMs, executeOnlyOnce: true);
        try
        {
#if NET6_0_OR_GREATER
            await using (ct.UnsafeRegister(
                static (state, token) => ((TaskCompletionSource<bool>)state!).TrySetCanceled(token), completion).ConfigureAwait(false))
            {
                return await completion.Task.ConfigureAwait(false);
            }
#else
            using var cancellation = ct.Register(() => completion.TrySetCanceled(ct));
            return await completion.Task.ConfigureAwait(false);
#endif
        }
        finally { registration.Unregister(null); }
    }
}
