namespace Choreography.PaymentService.Domain;

/// <summary>Projeção local construída a partir de OrderCreated (dados necessários para cobrar).</summary>
public sealed class PendingCharge
{
    public Guid OrderId { get; init; }
    public string CustomerId { get; init; } = "";
    public string Sku { get; init; } = "";
    public int Quantity { get; init; }
    public decimal Amount { get; init; }
    public string CardToken { get; init; } = "";
}
