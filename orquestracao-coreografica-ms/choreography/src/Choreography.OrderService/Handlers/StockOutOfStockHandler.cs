using Choreography.Contracts;
using Choreography.OrderService.Domain;
using Choreography.OrderService.Persistence;

namespace Choreography.OrderService.Handlers;

public sealed class StockOutOfStockHandler(OrderDbContext db, TimeProvider clock, ILogger<StockOutOfStockHandler> logger)
    : OrderEventHandler<StockOutOfStock>(db, clock, logger)
{
    protected override void Apply(Order order, StockOutOfStock e, DateTime now) =>
        Cancel(order, $"Sem estoque de {e.Sku}: solicitado {e.Requested}, disponível {e.Available}", now);
}
