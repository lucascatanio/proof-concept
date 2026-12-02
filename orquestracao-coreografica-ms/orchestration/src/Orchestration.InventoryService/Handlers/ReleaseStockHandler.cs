using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InventoryService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.InventoryService.Handlers;

/// <summary>COMPENSAÇÃO de ReserveStock: devolve as unidades ao estoque.</summary>
public sealed class ReleaseStockHandler(InventoryDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<ReleaseStockHandler> logger)
    : IMessageHandler<ReleaseStock>
{
    public async Task HandleAsync(ReleaseStock cmd, MessageContext context, CancellationToken ct)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == cmd.OrderId, ct);
        if (reservation is { IsActive: true })
        {
            var product = await db.Products.FindAsync([reservation.Sku], ct)
                          ?? throw new InvalidOperationException($"Produto {reservation.Sku} inexistente");
            reservation.Release(product, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("[COMPENSAÇÃO] Estoque reposto: +{Qty}x {Sku} (pedido {OrderId})", reservation.Quantity, reservation.Sku, cmd.OrderId);
        }

        await publisher.PublishAsync(Exchanges.Replies, new StockReleased(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
