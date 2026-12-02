namespace Choreography.PaymentService.Infrastructure;

public sealed class PaymentSimulationOptions
{
    /// <summary>Latência artificial da "adquirente".</summary>
    public int ProcessingDelayMs { get; set; }
}
