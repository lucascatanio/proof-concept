using Choreography.Contracts;
using Choreography.InventoryService.Domain;
using Choreography.InventoryService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.InventoryService.Handlers;

/// <summary>
/// Reage a OrderCreated. Reserva (ou rejeita) e grava StockReserved/StockOutOfStock no Outbox
/// na mesma transação da baixa de estoque — sem dual write.
/// </summary>
public sealed class OrderCreatedHandler(InventoryDbContext db, TimeProvider clock, ILogger<OrderCreatedHandler> logger)
    : IMessageHandler<OrderCreated>
{
    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;

        var now = clock.GetUtcNow().UtcDateTime;
        var product = await db.Products.FindAsync([e.Sku], ct);

        if (product is not null && product.CanReserve(e.Quantity))
        {
            var reservation = Reservation.Create(e.OrderId, product, e.Quantity, now);
            db.Reservations.Add(reservation);
            db.AddToOutbox(Exchanges.Events, new StockReserved(e.OrderId, reservation.Id, e.Sku, e.Quantity), e.OrderId, now);
            logger.LogInformation("Reservado {Qty}x {Sku} para {OrderId} (restam {Available})", e.Quantity, e.Sku, e.OrderId, product.Available);
        }
        else
        {
            var available = product?.Available ?? 0;
            db.AddToOutbox(Exchanges.Events, new StockOutOfStock(e.OrderId, e.Sku, e.Quantity, available), e.OrderId, now);
            logger.LogWarning("Sem estoque de {Sku} para {OrderId}: pedido {Qty}, disponível {Available}", e.Sku, e.OrderId, e.Quantity, available);
        }

        await db.SaveChangesAsync(ct); // estoque + reserva + outbox + inbox: UMA transação
    }
}
