using Choreography.Contracts;
using Choreography.InventoryService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.InventoryService.Handlers;

/// <summary>COMPENSAÇÃO coreografada: ao ouvir PaymentFailed, o próprio Inventory decide repor o estoque.</summary>
public sealed class PaymentFailedHandler(InventoryDbContext db, TimeProvider clock, ILogger<PaymentFailedHandler> logger)
    : IMessageHandler<PaymentFailed>
{
    public async Task HandleAsync(PaymentFailed e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;

        var now = clock.GetUtcNow().UtcDateTime;
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == e.OrderId, ct);
        if (reservation is { IsActive: true })
        {
            var product = await db.Products.FindAsync([reservation.Sku], ct)
                          ?? throw new InvalidOperationException($"Produto {reservation.Sku} inexistente");
            reservation.Release(product, now);
            db.AddToOutbox(Exchanges.Events, new StockReleased(e.OrderId, reservation.Sku, reservation.Quantity), e.OrderId, now);
            logger.LogWarning("[COMPENSAÇÃO] Estoque reposto: +{Qty}x {Sku} (pedido {OrderId})", reservation.Quantity, reservation.Sku, e.OrderId);
        }

        await db.SaveChangesAsync(ct);
    }
}
