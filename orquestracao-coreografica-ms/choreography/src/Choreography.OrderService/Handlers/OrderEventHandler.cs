using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.OrderService.Handlers;

/// <summary>Base para os handlers do OrderService: Inbox (idempotência) + mudança de estado + Outbox no mesmo SaveChanges.</summary>
public abstract class OrderEventHandler<TEvent>(OrderDbContext db, TimeProvider clock, ILogger logger) : IMessageHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    protected ILogger Logger => logger;

    public async Task HandleAsync(TEvent message, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct))
        {
            logger.LogInformation("Evento duplicado {Type} ({MessageId}) ignorado", context.Type, context.MessageId);
            return;
        }

        var order = await db.Orders.FindAsync([message.OrderId], ct)
                    ?? throw new InvalidOperationException($"Pedido {message.OrderId} não encontrado");
        Apply(order, message, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
    }

    protected abstract void Apply(Order order, TEvent message, DateTime now);

    /// <summary>Compensação: cancela o pedido e, se cancelou, grava OrderCancelled no Outbox.</summary>
    protected void Cancel(Order order, string reason, DateTime now)
    {
        if (!order.Cancel(reason, now))
        {
            logger.LogWarning("Pedido {OrderId} em {Status}: cancelamento ignorado", order.Id, order.Status);
            return;
        }

        db.AddToOutbox(Exchanges.Events, new OrderCancelled(order.Id, reason), order.Id, now);
        logger.LogWarning("[COMPENSAÇÃO] Pedido {OrderId} cancelado: {Reason}", order.Id, reason);
    }
}
