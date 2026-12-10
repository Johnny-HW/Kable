namespace Kable.Gem300.Abstractions;

/// <summary>
/// Structured SEMI E39/E87 error item encoded as &lt;L,2 &lt;U4 ERRCODE&gt; &lt;A ERRTEXT&gt;&gt;.
/// </summary>
public sealed record Gem300Error(uint Code, string Text);

/// <summary>
/// Standard SEMI E39 / E87 error codes used in S14Fx and S3Fx acknowledgements.
/// </summary>
public static class Gem300ErrorCodes
{
    public const uint NoError = 0;
    public const uint UnknownObjectInSpecifier = 1;
    public const uint UnknownTargetObjectType = 2;
    public const uint UnknownObjectInstance = 3;
    public const uint UnknownAttributeName = 4;
    public const uint ReadOnlyAttributeAccessDenied = 5;
    public const uint UnknownObjectType = 6;
    public const uint InvalidAttributeValue = 7;
    public const uint SyntaxError = 8;
    public const uint VerificationFailed = 9;
    public const uint PortInUse = 10;
    public const uint IncorrectState = 11;
    public const uint ActionWillNotBeCompleted = 12;
    public const uint ActionAlreadyInProgress = 13;
    public const uint CannotPerformNow = 14;
    public const uint DuplicateObject = 15;
    public const uint InsufficientParameters = 16;
    public const uint InvalidParameterValue = 17;
    public const uint ResourceNotAvailable = 18;
    public const uint CarrierAlreadyExists = 19;
    public const uint CarrierIdVerificationFailed = 20;
    public const uint SlotMapVerificationFailed = 21;
    public const uint InvalidPortId = 22;
}
