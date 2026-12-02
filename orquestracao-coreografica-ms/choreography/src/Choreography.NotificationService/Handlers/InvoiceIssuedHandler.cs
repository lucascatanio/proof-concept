using Choreography.Contracts;
using Choreography.NotificationService.Domain;
using Choreography.NotificationService.Persistence;

namespace Choreography.NotificationService.Handlers;

public sealed class InvoiceIssuedHandler(NotificationDbContext db, IEmailSender emailSender, TimeProvider clock)
    : NotifyHandler<InvoiceIssued>(db, emailSender, clock)
{
    protected override NotificationKind Kind => NotificationKind.OrderConfirmed;
    protected override string BuildMessage(InvoiceIssued e) => $"Pedido {e.OrderId} confirmado! NF {e.InvoiceNumber}";
}
