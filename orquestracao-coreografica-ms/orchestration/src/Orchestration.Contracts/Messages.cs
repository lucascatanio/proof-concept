namespace Orchestration.Contracts;

/// <summary>Topologia do broker na orquestração: comandos (orquestrador -> serviços) e respostas (serviços -> orquestrador).</summary>
public static class Exchanges
{
    public const string Commands = "orchestration.commands";
    public const string Replies = "orchestration.replies";
}

public static class Queues
{
    public const string Orchestrator = "orch.checkout-orchestrator.replies";
    public const string OrderService = "orch.order-service.commands";
    public const string InventoryService = "orch.inventory-service.commands";
    public const string PaymentService = "orch.payment-service.commands";
    public const string InvoiceService = "orch.invoice-service.commands";
    public const string NotificationService = "orch.notification-service.commands";
}

/// <summary>Toda mensagem da saga carrega o SagaId (correlação) e o OrderId (chave de idempotência nos serviços).</summary>
public interface ISagaMessage
{
    Guid SagaId { get; }
    Guid OrderId { get; }
}

public enum NotificationKind { OrderConfirmed, OrderCancelled }

// ───────────────────────────── Comandos (orquestrador -> serviço) ─────────────────────────────
public sealed record CreateOrder(Guid SagaId, Guid OrderId, string CustomerId, string Sku, int Quantity, decimal Amount) : ISagaMessage;
public sealed record CancelOrder(Guid SagaId, Guid OrderId, string Reason) : ISagaMessage;   // compensação de CreateOrder
public sealed record ReserveStock(Guid SagaId, Guid OrderId, string Sku, int Quantity) : ISagaMessage;
public sealed record ReleaseStock(Guid SagaId, Guid OrderId) : ISagaMessage;                 // compensação de ReserveStock
public sealed record ProcessPayment(Guid SagaId, Guid OrderId, string CustomerId, decimal Amount, string CardToken) : ISagaMessage;
public sealed record IssueInvoice(Guid SagaId, Guid OrderId, string CustomerId, string Sku, int Quantity, decimal Amount, int Attempt) : ISagaMessage;
public sealed record SendNotification(Guid SagaId, Guid OrderId, string CustomerId, string Email, NotificationKind Kind, string Message, int Attempt) : ISagaMessage;

// ───────────────────────────── Respostas (serviço -> orquestrador) ─────────────────────────────
public sealed record OrderCreated(Guid SagaId, Guid OrderId) : ISagaMessage;
public sealed record OrderCancelled(Guid SagaId, Guid OrderId) : ISagaMessage;
public sealed record StockReserved(Guid SagaId, Guid OrderId, Guid ReservationId) : ISagaMessage;
public sealed record StockOutOfStock(Guid SagaId, Guid OrderId, string Sku, int Requested, int Available) : ISagaMessage;
public sealed record StockReleased(Guid SagaId, Guid OrderId) : ISagaMessage;
public sealed record PaymentApproved(Guid SagaId, Guid OrderId, Guid PaymentId) : ISagaMessage;
public sealed record PaymentFailed(Guid SagaId, Guid OrderId, string Reason) : ISagaMessage;
public sealed record InvoiceIssued(Guid SagaId, Guid OrderId, string InvoiceNumber) : ISagaMessage;
public sealed record InvoiceFailed(Guid SagaId, Guid OrderId, string Reason) : ISagaMessage;
public sealed record NotificationSent(Guid SagaId, Guid OrderId) : ISagaMessage;
public sealed record NotificationFailed(Guid SagaId, Guid OrderId, string Reason) : ISagaMessage;
