using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;

namespace Choreography.OrderService.Handlers;

public sealed class InvoiceIssuedHandler(OrderDbContext db, TimeProvider clock, ILogger<InvoiceIssuedHandler> logger)
    : OrderEventHandler<InvoiceIssued>(db, clock, logger)
{
    protected override void Apply(Order order, InvoiceIssued e, DateTime now)
    {
        order.Complete(e.InvoiceNumber, now);
        Logger.LogInformation("Pedido {OrderId} CONCLUÍDO (NF {Invoice})", order.Id, e.InvoiceNumber);
    }
}
