namespace Kable.Codecs;

/// <summary>
/// Optional fast-path extension of <see cref="IProtocolCodec{TMessage}"/> for codecs whose
/// correlation identifier fits within an unsigned 64-bit integer without string allocation.
/// </summary>
public interface INumericCorrelationCodec<TMessage> : IProtocolCodec<TMessage>
{
    /// <summary>
    /// Attempts to extract a numeric correlation key from <paramref name="message"/> without heap allocation.
    /// </summary>
    bool TryExtractCorrelationKey(TMessage message, out ulong key);
}
