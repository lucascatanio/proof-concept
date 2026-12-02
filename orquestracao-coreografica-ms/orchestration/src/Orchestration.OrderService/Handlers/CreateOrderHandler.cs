using Orchestration.Contracts;
using Orchestration.OrderService.Domain;
using Orchestration.OrderService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.OrderService.Handlers;

/// <summary>
/// Na orquestração os serviços são "burros": executam o comando e respondem.
/// Idempotência por chave de negócio (OrderId): reenvios do orquestrador produzem a mesma resposta.
/// A resposta é publicada após o commit local; se o processo cair entre os dois, o orquestrador
/// reenviará o comando por timeout e este handler responderá de novo sem duplicar efeitos.
/// </summary>
public sealed class CreateOrderHandler(OrderDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<CreateOrderHandler> logger)
    : IMessageHandler<CreateOrder>
{
    public async Task HandleAsync(CreateOrder cmd, MessageContext context, CancellationToken ct)
    {
        if (await db.Orders.FindAsync([cmd.OrderId], ct) is null)
        {
            db.Orders.Add(Order.Create(cmd.OrderId, cmd.SagaId, cmd.CustomerId, cmd.Sku, cmd.Quantity, cmd.Amount, clock.GetUtcNow().UtcDateTime));
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Pedido {OrderId} criado", cmd.OrderId);
        }

        await publisher.PublishAsync(Exchanges.Replies, new OrderCreated(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
