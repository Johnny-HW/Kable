# Failures and shutdown

Start with [your first connection](GETTING_STARTED.md) for the normal string-query flow.
Replace the sample endpoint and commands with your device's specification.

## Decide what to do after failure

```mermaid
flowchart TD
    A[Request failed] --> B{Failure kind}
    B -->|Physical disconnect| C[Dispose the old client]
    B -->|Timeout or cancellation| D{Still waiting for FIFO lock}
    D -->|Yes| E[Session may remain usable]
    D -->|No| F{Request mode}
    F -->|FIFO| C
    F -->|CID| G[Release this request; session may remain usable]
    B -->|FIFO send tracing fails before reply confirmation| C
    C --> H[Check equipment state]
    H --> I[Create a new client or wait for recovery wrapper]
    I --> J[Decide the next operation]
    E --> J
    G --> K[Check CID reuse and late reply policy]
    K --> J
```

FIFO timeout or cancellation after acquiring the lock closes the connection even during outbound waits.
This flow covers general client requests. Initial connection failures and server sends follow their own guides.
A failed command may have executed; recovery wrappers do not automatically replay failed commands.

## What to do after a failure

| Situation | Result visible to the caller | Next action |
| --- | --- | --- |
| Initial connection fails | Exception from the connection method | Check endpoint, equipment and transport configuration |
| FIFO reply times out after transmission | `DeviceTimeoutException`, connection closed | Dispose and open a new client; check whether the equipment executed the command |
| FIFO request canceled after transmission | `OperationCanceledException`, connection closed | End the canceled application operation; reconnect before resuming |
| Canceled before request/FIFO lock acquired | Cancellation exception; session can remain usable | Handle cancellation; consult the lifecycle matrix |
| Physical disconnection | Pending requests fail with `DeviceDisconnectedException` | Restore connectivity and check device state |
| CID request times out | The request fails; session can remain usable | Follow the protocol's CID reuse and late-response rules |
| Request during recovery | `DeviceDisconnectedException` | Observe recovery before deciding the next operation |

An exception does not prove that the equipment did not execute a command.
Check actual device state before repeating motion, write or start commands.
Calling `StartAsync` again on the same closed session does not restore it.

## Why a failed FIFO session needs a new connection

Canceling the wait for request A does not prove that the equipment stopped executing A.
If request B reuses the connection, a delayed reply to A could otherwise be consumed as B's reply.

Kable manages this boundary through its FIFO lifetime contract. If timeout or cancellation
ends the session after FIFO lock acquisition and before reply confirmation, do not issue the
next query through that client. Dispose it and create a new client, or observe the recovery wrapper.
Check device state before deciding the next command; do not blindly repeat a failed command.

Cancellation before starting a request or while waiting for the FIFO lock, and CID request
failures, follow different rules. Consult the [lifecycle matrix](CONNECTION_LIFECYCLE.md).
Timeout and cancellation request asynchronous completion; they are not exact real-time deadlines.
Await DisposeAsync separately to complete resource cleanup.

Delayed-reply rejection, cancellation, peer closure, and pending-work cleanup follow the [session lifetime](CONNECTION_LIFECYCLE.md) contracts verified by `Kable.Tests`. TCP FIN observations do not measure physical cable-loss detection, and short resource observations do not establish long-term leak freedom.

## Handle QueryAsync failures where you await them

```csharp
using Kable.Exceptions;
using Kable.Simple;

using var lifetime = new CancellationTokenSource();
try
{
    await using var device = await KableSimple.OpenTcpAsync("192.168.0.100", 9000, ct: lifetime.Token);
    Console.WriteLine(await device.QueryAsync("STATUS?", TimeSpan.FromSeconds(2), lifetime.Token));
}
catch (DeviceTimeoutException ex)
{
    Console.Error.WriteLine($"{ex.Command}: no reply within {ex.Timeout}. Reconnect and check device state.");
}
catch (DeviceDisconnectedException ex)
{
    Console.Error.WriteLine($"Disconnected: {ex.Message}");
}
catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
{
    Console.WriteLine("The caller canceled the operation.");
}
```

Initial connection errors or other exceptions not caught here propagate to the application.
The `ErrorOccurred` event does not replace awaiting and handling `QueryAsync` failures.
Use it to observe background receiving and event-handler failures.

## Optional connection recovery

```csharp
using Kable.Simple;
using Kable.Simple.Reconnecting;

using var lifetime = new CancellationTokenSource();
await using var device = await ReconnectingKableClient.OpenAsync(
    ct => KableSimple.OpenTcpAsync("192.168.0.100", 9000, ct: ct),
    new ReconnectOptions
    {
        MaxAttempts = 3,
        RetryDelay = TimeSpan.FromSeconds(1),
        ConnectTimeout = TimeSpan.FromSeconds(5)
    }, lifetime.Token);
Action onReconnected = () => Console.WriteLine("A new connection is ready. Check device state.");
device.Reconnected += onReconnected;
try
{
    Console.WriteLine(await device.QueryAsync("STATUS?", ct: lifetime.Token));
}
finally
{
    device.Reconnected -= onReconnected;
}
```

This short example demonstrates recovery options and subscription lifetime. Keep the wrapper
alive while the application needs recovery. Initial connection errors propagate from OpenAsync.
Subsequent outages are restored using new clients. Failed commands are not replayed or queued.
`Reconnected` indicates connectivity, not successful execution of a previous command.
Inspect `RecoveryTask` and `LastError` when retries are exhausted.
The OpenAsync token applies to the initial connection. DisposeAsync ends the returned wrapper's lifetime.

## Shutdown sequence

1. Stop scheduling new device operations in the application.
2. Cancel the token for application-owned repeated work.
3. Await the retained worker Tasks. Handle expected cancellation and report other errors.
4. Unsubscribe events and dispose the client with `DisposeAsync` or `await using`.

See the [cancel-and-await example](GETTING_STARTED.md) for application polling.
Do not block inside communication events with `.Wait()`, `.Result` or synchronous disposal.
[Configuration and events](DEVELOPER_USAGE.md) explains UI-thread dispatch.

For diagnostics, retain the exception, device ID/endpoint, command, connection/query deadlines
and recent `ICommObserver` traffic. See [observability](03_OBSERVABILITY_LOGGING.md).

## Diagnostic failures and FIFO lifetime in 1.10.1

If send tracing fails after a FIFO command is transmitted but before its response is confirmed,
the session closes. Dispose that client and create a new connection even when the caller sees
an observer exception. Check equipment state before retrying: transmission may have succeeded.

FIFO and CID timeout logging failures do not replace DeviceTimeoutException. The logging failure is
retained in ex.Data["TraceException"]. If message ToString() fails, Command is "UnknownCommand"
and ex.Data["CommandFormattingException"] retains the cause. These entries exist only when
that diagnostic operation fails. CID timeouts fail only the affected request and keep the session alive.

After a physical disconnection, State transitions through Stopping to Stopped. StartAsync on the
same session fails; create a fresh session to reconnect. KableSession.LastCleanupError exposes
automatic cleanup failures. Awaiting StopAsync/DisposeAsync reports the shared cleanup failure.
