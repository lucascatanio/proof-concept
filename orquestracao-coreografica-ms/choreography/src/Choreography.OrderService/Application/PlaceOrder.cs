using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.OrderService.Application;

/// <summary>Caso de uso de entrada da saga coreografada.</summary>
public sealed class PlaceOrder(OrderDbContext db, TimeProvider clock)
{
    public async Task<Order> ExecuteAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var order = Order.Place(request.CustomerId, request.Email, request.Sku, request.Quantity, request.Amount, now);
        db.Orders.Add(order);

        // TRANSACTIONAL OUTBOX: o evento entra na tabela OutboxMessages na MESMA transação do INSERT do pedido.
        // Ou os dois são gravados, ou nenhum. Nada de "salvei o pedido mas o evento se perdeu" (dual write).
        db.AddToOutbox(Exchanges.Events,
            new OrderCreated(order.Id, order.CustomerId, order.Email, order.Sku, order.Quantity, order.Amount, request.CardTokenOrDefault),
            order.Id, now);

        await db.SaveChangesAsync(ct);
        return order;
    }
}
