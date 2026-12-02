using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;

namespace Choreography.OrderService.Handlers;

public sealed class PaymentFailedHandler(OrderDbContext db, TimeProvider clock, ILogger<PaymentFailedHandler> logger)
    : OrderEventHandler<PaymentFailed>(db, clock, logger)
{
    protected override void Apply(Order order, PaymentFailed e, DateTime now) =>
        Cancel(order, $"Pagamento recusado: {e.Reason}", now);
}
