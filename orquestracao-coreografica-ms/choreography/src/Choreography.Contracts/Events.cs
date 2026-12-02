namespace Choreography.Contracts;

/// <summary>
/// Na coreografia existe um único exchange (topic) de EVENTOS DE DOMÍNIO. Ninguém envia comandos:
/// cada serviço publica fatos ("algo aconteceu") e decide sozinho a que fatos reagir.
/// </summary>
public static class Exchanges
{
    public const string Events = "choreography.events";
}

public static class Queues
{
    public const string OrderService = "chor.order-service";
    public const string InventoryService = "chor.inventory-service";
    public const string PaymentService = "chor.payment-service";
    public const string InvoiceService = "chor.invoice-service";
    public const string NotificationService = "chor.notification-service";
}

public interface IIntegrationEvent
{
    Guid OrderId { get; }
}

/// <summary>OrderService -> (Inventory, Payment, Notification). Payment e Notification guardam projeções locais.</summary>
public sealed record OrderCreated(Guid OrderId, string CustomerId, string Email, string Sku, int Quantity, decimal Amount, string CardToken) : IIntegrationEvent;

/// <summary>InventoryService -> Payment.</summary>
public sealed record StockReserved(Guid OrderId, Guid ReservationId, string Sku, int Quantity) : IIntegrationEvent;

/// <summary>InventoryService -> Order (cancelar).</summary>
public sealed record StockOutOfStock(Guid OrderId, string Sku, int Requested, int Available) : IIntegrationEvent;

/// <summary>InventoryService (após compensar) -> ninguém obrigatório; útil para auditoria/rastreio.</summary>
public sealed record StockReleased(Guid OrderId, string Sku, int Quantity) : IIntegrationEvent;

/// <summary>PaymentService -> (Order, Invoice). PIVÔ: a partir daqui ninguém compensa.</summary>
public sealed record PaymentApproved(Guid OrderId, Guid PaymentId, string CustomerId, string Sku, int Quantity, decimal Amount) : IIntegrationEvent;

/// <summary>PaymentService -> (Inventory: repor estoque, Order: cancelar).</summary>
public sealed record PaymentFailed(Guid OrderId, string Reason) : IIntegrationEvent;

/// <summary>OrderService -> Notification.</summary>
public sealed record OrderCancelled(Guid OrderId, string Reason) : IIntegrationEvent;

/// <summary>InvoiceService -> (Order: concluir, Notification: confirmar ao cliente).</summary>
public sealed record InvoiceIssued(Guid OrderId, string InvoiceNumber) : IIntegrationEvent;
