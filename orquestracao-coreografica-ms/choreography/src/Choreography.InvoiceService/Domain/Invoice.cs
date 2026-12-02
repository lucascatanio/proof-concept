namespace Choreography.InvoiceService.Domain;

public sealed class Invoice
{
    private Invoice() { } // EF Core

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Number { get; private set; } = "";
    public string CustomerId { get; private set; } = "";
    public string Sku { get; private set; } = "";
    public int Quantity { get; private set; }
    public decimal Amount { get; private set; }
    public int FailedAttemptsBeforeSuccess { get; private set; }
    public DateTime IssuedAt { get; private set; }

    public static Invoice Issue(Guid orderId, string number, string customerId, string sku, int quantity, decimal amount,
        int failedAttemptsBeforeSuccess, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(number);
        return new Invoice
        {
            Id = Guid.NewGuid(), OrderId = orderId, Number = number, CustomerId = customerId, Sku = sku,
            Quantity = quantity, Amount = amount, FailedAttemptsBeforeSuccess = failedAttemptsBeforeSuccess, IssuedAt = now,
        };
    }
}
