namespace Orchestration.PaymentService.Domain;

public sealed class Payment
{
    private Payment() { } // EF Core

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string CustomerId { get; private set; } = "";
    public decimal Amount { get; private set; }
    public PaymentStatus Status { get; private set; }
    public string? DeclineReason { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public bool IsApproved => Status == PaymentStatus.Approved;

    public static Payment Record(Guid orderId, string customerId, decimal amount, CardAuthorization authorization, DateTime now) => new()
    {
        Id = Guid.NewGuid(), OrderId = orderId, CustomerId = customerId, Amount = amount,
        Status = authorization.Approved ? PaymentStatus.Approved : PaymentStatus.Declined,
        DeclineReason = authorization.DeclineReason, CreatedAt = now,
    };
}
