namespace Kable.SharedMemory;

using System.IO.Pipes;

public sealed partial class SharedMemoryConnectionContext
{
    private readonly PipeStream? _controlPipe;
    private readonly Task _controlTask = Task.CompletedTask;

    /// <summary>The generation shared by both managed endpoints; null for raw endpoints.</summary>
    public Guid? SessionGeneration { get; private set; }

    private async Task MonitorControlAsync(PipeStream pipe, CancellationToken ct)
    {
        try
        {
            // EOF, an unexpected byte, or a pipe error all terminate only this IPC generation.
            await SharedMemoryCompat.ReadAsync(pipe, new byte[1], ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Local endpoint shutdown cancels its control read.
        }
        catch (IOException)
        {
            // A process crash can surface as a broken control pipe rather than EOF.
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
            // StopPumps closes the control handle after publishing cancellation.
        }
        finally { StopPumps(); }
    }
}
