namespace Kable.Exceptions;

using Kable.Localization;

/// <summary>
/// Common error contract exposing structured Kable error codes and localized descriptions.
/// </summary>
public interface IKableError
{
    KableErrorCode ErrorCode { get; }
    string GetLocalizedMessage();
}
