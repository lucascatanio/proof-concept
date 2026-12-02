using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;

namespace Choreography.OrderService.Handlers;

public sealed class PaymentApprovedHandler(OrderDbContext db, TimeProvider clock, ILogger<PaymentApprovedHandler> logger)
    : OrderEventHandler<PaymentApproved>(db, clock, logger)
{
    protected override void Apply(Order order, PaymentApproved e, DateTime now)
    {
        if (order.MarkPaid(e.PaymentId, now))
            Logger.LogInformation("Pedido {OrderId} PAGO (pivô ultrapassado)", order.Id);
    }
}
