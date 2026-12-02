using Choreography.Contracts;
using Choreography.NotificationService.Domain;
using Choreography.NotificationService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.NotificationService.Handlers;

/// <summary>Alimenta a projeção local <see cref="CustomerContact"/>.</summary>
public sealed class OrderCreatedHandler(NotificationDbContext db) : IMessageHandler<OrderCreated>
{
    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;
        if (await db.Contacts.FindAsync([e.OrderId], ct) is null)
            db.Contacts.Add(new CustomerContact { OrderId = e.OrderId, CustomerId = e.CustomerId, Email = e.Email });
        await db.SaveChangesAsync(ct);
    }
}
