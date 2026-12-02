using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InventoryService.Domain;
using Orchestration.InventoryService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.InventoryService.Handlers;

public sealed class ReserveStockHandler(InventoryDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<ReserveStockHandler> logger)
    : IMessageHandler<ReserveStock>
{
    public async Task HandleAsync(ReserveStock cmd, MessageContext context, CancellationToken ct)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == cmd.OrderId, ct)
                          ?? await ReserveAsync(cmd, ct);

        ISagaMessage reply = reservation.IsActive
            ? new StockReserved(cmd.SagaId, cmd.OrderId, reservation.Id)
            : new StockOutOfStock(cmd.SagaId, cmd.OrderId, cmd.Sku, cmd.Quantity, await AvailableAsync(cmd.Sku, ct));
        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }

    private async Task<Reservation> ReserveAsync(ReserveStock cmd, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var product = await db.Products.FindAsync([cmd.Sku], ct);

        Reservation reservation;
        if (product is not null && product.CanReserve(cmd.Quantity))
        {
            reservation = Reservation.Create(cmd.OrderId, product, cmd.Quantity, now);
            logger.LogInformation("Reservado {Qty}x {Sku} para {OrderId} (restam {Available})", cmd.Quantity, cmd.Sku, cmd.OrderId, product.Available);
        }
        else
        {
            var available = product?.Available ?? 0;
            reservation = Reservation.Reject(cmd.OrderId, cmd.Sku, cmd.Quantity, available, now);
            logger.LogWarning("Sem estoque de {Sku} para {OrderId}: pedido {Qty}, disponível {Available}", cmd.Sku, cmd.OrderId, cmd.Quantity, available);
        }

        db.Reservations.Add(reservation);
        await db.SaveChangesAsync(ct);
        return reservation;
    }

    private async Task<int> AvailableAsync(string sku, CancellationToken ct) =>
        (await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Sku == sku, ct))?.Available ?? 0;
}
