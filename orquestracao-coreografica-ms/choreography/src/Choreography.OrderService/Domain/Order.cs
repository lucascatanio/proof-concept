namespace Choreography.OrderService.Domain;

/// <summary>
/// Pedido. As transições de estado ficam AQUI (e não nos handlers):
/// Pending -> Paid -> Completed, ou Pending -> Cancelled. Depois do pagamento não há cancelamento.
/// </summary>
public sealed class Order
{
    private Order() { } // EF Core

    public Guid Id { get; private set; }
    public string CustomerId { get; private set; } = "";
    public string Email { get; private set; } = "";
    public string Sku { get; private set; } = "";
    public int Quantity { get; private set; }
    public decimal Amount { get; private set; }
    public OrderStatus Status { get; private set; }
    public Guid? PaymentId { get; private set; }
    public string? InvoiceNumber { get; private set; }
    public string? CancellationReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public int Version { get; private set; }

    public static Order Place(string customerId, string email, string sku, int quantity, decimal amount, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);

        return new Order
        {
            Id = Guid.NewGuid(), CustomerId = customerId, Email = email, Sku = sku, Quantity = quantity, Amount = amount,
            Status = OrderStatus.Pending, CreatedAt = now, UpdatedAt = now,
        };
    }

    /// <summary>Pivô ultrapassado. Retorna false (e não altera nada) se o pedido não está pendente.</summary>
    public bool MarkPaid(Guid paymentId, DateTime now)
    {
        if (Status != OrderStatus.Pending) return false;
        Status = OrderStatus.Paid;
        PaymentId = paymentId;
        Touch(now);
        return true;
    }

    public void Complete(string invoiceNumber, DateTime now)
    {
        InvoiceNumber = invoiceNumber;
        if (Status is OrderStatus.Paid or OrderStatus.Pending) Status = OrderStatus.Completed;
        Touch(now);
    }

    /// <summary>Compensação. Só um pedido pendente pode ser cancelado; retorna false caso contrário.</summary>
    public bool Cancel(string reason, DateTime now)
    {
        if (Status != OrderStatus.Pending) return false;
        Status = OrderStatus.Cancelled;
        CancellationReason = reason;
        Touch(now);
        return true;
    }

    private void Touch(DateTime now)
    {
        UpdatedAt = now;
        Version++;
    }
}
