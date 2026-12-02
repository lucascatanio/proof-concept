namespace Choreography.InventoryService.Domain;

public sealed class Reservation
{
    private Reservation() { } // EF Core

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Sku { get; private set; } = "";
    public int Quantity { get; private set; }
    public ReservationStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ReleasedAt { get; private set; }

    public bool IsActive => Status == ReservationStatus.Reserved;

    /// <summary>Reserva as unidades no produto e registra a reserva.</summary>
    public static Reservation Create(Guid orderId, Product product, int quantity, DateTime now)
    {
        product.Reserve(quantity);
        return new Reservation
        {
            Id = Guid.NewGuid(), OrderId = orderId, Sku = product.Sku, Quantity = quantity,
            Status = ReservationStatus.Reserved, CreatedAt = now,
        };
    }

    /// <summary>Compensação: devolve as unidades ao produto.</summary>
    public void Release(Product product, DateTime now)
    {
        if (!IsActive) throw new InvalidOperationException($"Reserva {Id} não está ativa");
        if (product.Sku != Sku) throw new ArgumentException($"Reserva {Id} é de {Sku}, não de {product.Sku}", nameof(product));
        product.Release(Quantity);
        Status = ReservationStatus.Released;
        ReleasedAt = now;
    }
}
