using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.OrderService;

public enum OrderStatus { Created, Cancelled }

public sealed class Order
{
    public Guid Id { get; set; }
    public Guid SagaId { get; set; }
    public string CustomerId { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public OrderStatus Status { get; set; }
    public string? CancellationReason { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("Orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
}

/// <summary>
/// Na orquestração os serviços são "burros": executam o comando e respondem.
/// Idempotência por chave de negócio (OrderId): reenvios do orquestrador produzem a mesma resposta.
/// A resposta é publicada após o commit local; se o processo cair entre os dois, o orquestrador
/// reenviará o comando por timeout e este handler responderá de novo sem duplicar efeitos.
/// </summary>
public sealed class CreateOrderHandler(OrderDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<CreateOrderHandler> logger)
    : IMessageHandler<CreateOrder>
{
    public async Task HandleAsync(CreateOrder cmd, MessageContext context, CancellationToken ct)
    {
        var order = await db.Orders.FindAsync([cmd.OrderId], ct);
        if (order is null)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            db.Orders.Add(new Order
            {
                Id = cmd.OrderId, SagaId = cmd.SagaId, CustomerId = cmd.CustomerId, Sku = cmd.Sku,
                Quantity = cmd.Quantity, Amount = cmd.Amount, Status = OrderStatus.Created, CreatedAt = now, UpdatedAt = now,
            });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Pedido {OrderId} criado", cmd.OrderId);
        }

        await publisher.PublishAsync(Exchanges.Replies, new OrderCreated(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}

/// <summary>COMPENSAÇÃO de CreateOrder.</summary>
public sealed class CancelOrderHandler(OrderDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<CancelOrderHandler> logger)
    : IMessageHandler<CancelOrder>
{
    public async Task HandleAsync(CancelOrder cmd, MessageContext context, CancellationToken ct)
    {
        var order = await db.Orders.FindAsync([cmd.OrderId], ct);
        if (order is { Status: OrderStatus.Created })
        {
            order.Status = OrderStatus.Cancelled;
            order.CancellationReason = cmd.Reason;
            order.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            logger.LogWarning("[COMPENSAÇÃO] Pedido {OrderId} cancelado: {Reason}", cmd.OrderId, cmd.Reason);
        }

        await publisher.PublishAsync(Exchanges.Replies, new OrderCancelled(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
