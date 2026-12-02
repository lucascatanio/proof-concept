using Choreography.Contracts;
using Choreography.NotificationService.Domain;
using Choreography.NotificationService.Persistence;

namespace Choreography.NotificationService.Handlers;

public sealed class OrderCancelledHandler(NotificationDbContext db, IEmailSender emailSender, TimeProvider clock)
    : NotifyHandler<OrderCancelled>(db, emailSender, clock)
{
    protected override NotificationKind Kind => NotificationKind.OrderCancelled;
    protected override string BuildMessage(OrderCancelled e) => $"Seu pedido {e.OrderId} foi cancelado: {e.Reason}";
}
