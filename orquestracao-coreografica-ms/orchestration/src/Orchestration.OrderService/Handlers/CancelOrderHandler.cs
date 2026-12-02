using Orchestration.Contracts;
using Orchestration.OrderService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.OrderService.Handlers;

/// <summary>COMPENSAÇÃO de CreateOrder.</summary>
public sealed class CancelOrderHandler(OrderDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<CancelOrderHandler> logger)
    : IMessageHandler<CancelOrder>
{
    public async Task HandleAsync(CancelOrder cmd, MessageContext context, CancellationToken ct)
    {
        var order = await db.Orders.FindAsync([cmd.OrderId], ct);
        if (order is not null && order.Cancel(cmd.Reason, clock.GetUtcNow().UtcDateTime))
        {
            await db.SaveChangesAsync(ct);
            logger.LogWarning("[COMPENSAÇÃO] Pedido {OrderId} cancelado: {Reason}", cmd.OrderId, cmd.Reason);
        }

        await publisher.PublishAsync(Exchanges.Replies, new OrderCancelled(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
