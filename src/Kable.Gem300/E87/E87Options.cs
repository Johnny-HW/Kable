namespace Kable.Gem300.E87;

/// <summary>
/// Configuration options for SEMI E87 Carrier Management Service (CMS).
/// </summary>
public sealed class E87Options
{
    public bool BypassCarrierIdVerification { get; set; }
    public bool BypassSlotMapVerification { get; set; }
    public bool AutoProceedOnIdVerified { get; set; }
    public int DefaultSlotCapacity { get; set; } = 25;
    public bool AutoCreateCarrierOnArrival { get; set; } = true;
}
