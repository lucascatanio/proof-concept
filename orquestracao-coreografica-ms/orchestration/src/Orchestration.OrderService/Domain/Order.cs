namespace Orchestration.OrderService.Domain;

public sealed class Order
{
    private Order() { } // EF Core

    public Guid Id { get; private set; }
    public Guid SagaId { get; private set; }
    public string CustomerId { get; private set; } = "";
    public string Sku { get; private set; } = "";
    public int Quantity { get; private set; }
    public decimal Amount { get; private set; }
    public OrderStatus Status { get; private set; }
    public string? CancellationReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static Order Create(Guid orderId, Guid sagaId, string customerId, string sku, int quantity, decimal amount, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);

        return new Order
        {
            Id = orderId, SagaId = sagaId, CustomerId = customerId, Sku = sku, Quantity = quantity, Amount = amount,
            Status = OrderStatus.Created, CreatedAt = now, UpdatedAt = now,
        };
    }

    /// <summary>Compensação de CreateOrder. Retorna false se o pedido já estava cancelado (idempotente).</summary>
    public bool Cancel(string reason, DateTime now)
    {
        if (Status != OrderStatus.Created) return false;
        Status = OrderStatus.Cancelled;
        CancellationReason = reason;
        UpdatedAt = now;
        return true;
    }
}
