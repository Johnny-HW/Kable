namespace Kable.Tests.Faults;

using System;
using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

internal static class TransportFaultTestHelpers
{
    internal static async Task<string> ReadAsciiLineAsync(PipeReader reader, CancellationToken ct)
    {
        while (true)
        {
            ReadResult result = await reader.ReadAsync(ct);
            ReadOnlySequence<byte> buffer = result.Buffer;
            var seqReader = new SequenceReader<byte>(buffer);
            if (seqReader.TryReadTo(out ReadOnlySequence<byte> line, (byte)'\n'))
            {
                string text = Encoding.ASCII.GetString(line.ToArray());
                reader.AdvanceTo(seqReader.Position);
                return text;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted || result.IsCanceled)
            {
                throw new EndOfStreamException("Unexpected end of stream before newline.");
            }
        }
    }

    internal sealed class SingleUseConnectionFactory(IConnectionContext context) : IConnectionFactory
    {
        private int _used;

        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
        {
            if (Interlocked.Exchange(ref _used, 1) != 0)
            {
                throw new InvalidOperationException("Single-use test factory cannot reconnect.");
            }

            return ValueTask.FromResult(context);
        }
    }

    internal sealed class BlockingThenFaultingStream(Exception fault) : Stream
    {
        private readonly TaskCompletionSource _faultGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void TriggerReadFault() => _faultGate.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;

        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw fault;

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _faultGate.Task.WaitAsync(cancellationToken);
            throw fault;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.CompletedTask;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
