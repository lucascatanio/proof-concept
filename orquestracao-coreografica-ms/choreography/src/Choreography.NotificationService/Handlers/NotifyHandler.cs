using Choreography.Contracts;
using Choreography.NotificationService.Domain;
using Choreography.NotificationService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.NotificationService.Handlers;

/// <summary>
/// Base dos handlers que enviam e-mail. Falha do provedor ou contato ainda não projetado sobem como exceção
/// => retry pelo broker.
/// </summary>
public abstract class NotifyHandler<TEvent>(NotificationDbContext db, IEmailSender emailSender, TimeProvider clock)
    : IMessageHandler<TEvent> where TEvent : IIntegrationEvent
{
    protected abstract NotificationKind Kind { get; }
    protected abstract string BuildMessage(TEvent e);

    public async Task HandleAsync(TEvent e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;
        if (await db.Notifications.AnyAsync(n => n.OrderId == e.OrderId && n.Kind == Kind, ct)) { await db.SaveChangesAsync(ct); return; }

        var contact = await db.Contacts.FindAsync([e.OrderId], ct)
                      ?? throw new ProjectionNotReadyException($"Contato do pedido {e.OrderId} ainda não recebido");

        var message = BuildMessage(e);
        await emailSender.SendAsync(contact.Email, Kind, message, ct);

        db.Notifications.Add(Notification.Sent(e.OrderId, Kind, contact.Email, message, clock.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(ct);
    }
}
