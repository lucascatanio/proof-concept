using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.NotificationService.Domain;
using Orchestration.NotificationService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.NotificationService.Handlers;

/// <summary>TRANSAÇÃO RETENTÁVEL: falha no provedor de e-mail => NotificationFailed; o orquestrador re-tenta.</summary>
public sealed class SendNotificationHandler(
    NotificationDbContext db,
    IEmailSender emailSender,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<SendNotificationHandler> logger) : IMessageHandler<SendNotification>
{
    public async Task HandleAsync(SendNotification cmd, MessageContext context, CancellationToken ct)
    {
        var alreadySent = await db.Notifications.AnyAsync(n => n.OrderId == cmd.OrderId && n.Kind == cmd.Kind, ct);
        var reply = alreadySent ? new NotificationSent(cmd.SagaId, cmd.OrderId) : await TrySendAsync(cmd, ct);
        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }

    private async Task<ISagaMessage> TrySendAsync(SendNotification cmd, CancellationToken ct)
    {
        try
        {
            await emailSender.SendAsync(cmd.Email, cmd.Kind, cmd.Message, ct);
        }
        catch (EmailProviderUnavailableException ex)
        {
            logger.LogWarning("Provedor de e-mail indisponível para {OrderId} (tentativa {Attempt})", cmd.OrderId, cmd.Attempt);
            return new NotificationFailed(cmd.SagaId, cmd.OrderId, ex.Message);
        }

        db.Notifications.Add(Notification.Sent(cmd.OrderId, cmd.Kind, cmd.Email, cmd.Message, clock.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(ct);
        return new NotificationSent(cmd.SagaId, cmd.OrderId);
    }
}
