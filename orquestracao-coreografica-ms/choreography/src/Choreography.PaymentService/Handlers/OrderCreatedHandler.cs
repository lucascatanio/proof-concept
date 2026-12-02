using Choreography.Contracts;
using Choreography.PaymentService.Domain;
using Choreography.PaymentService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.PaymentService.Handlers;

/// <summary>Alimenta a projeção local <see cref="PendingCharge"/>.</summary>
public sealed class OrderCreatedHandler(PaymentDbContext db) : IMessageHandler<OrderCreated>
{
    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;
        if (await db.PendingCharges.FindAsync([e.OrderId], ct) is null)
        {
            db.PendingCharges.Add(new PendingCharge
            {
                OrderId = e.OrderId, CustomerId = e.CustomerId, Sku = e.Sku, Quantity = e.Quantity,
                Amount = e.Amount, CardToken = e.CardToken,
            });
        }
        await db.SaveChangesAsync(ct);
    }
}
