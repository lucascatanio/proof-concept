namespace Orchestration.PaymentService.Infrastructure;

public sealed class PaymentSimulationOptions
{
    /// <summary>Latência artificial da "adquirente" — útil para derrubar o orquestrador no meio do fluxo.</summary>
    public int ProcessingDelayMs { get; set; }
}
