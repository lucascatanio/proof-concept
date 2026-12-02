using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.OrderService;

public enum OrderStatus { Pending, Paid, Completed, Cancelled }

public sealed class Order
{
    public Guid Id { get; set; }
    public string CustomerId { get; set; } = "";
    public string Email { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public OrderStatus Status { get; set; }
    public Guid? PaymentId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? CancellationReason { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public int Version { get; set; }
}

public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(e =>
        {
            e.ToTable("Orders");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        modelBuilder.ApplyOutboxAndInbox();
    }
}

public sealed record PlaceOrderRequest(string CustomerId, string Email, string Sku, int Quantity, decimal Amount, string? CardToken);

/// <summary>Caso de uso de entrada da saga coreografada.</summary>
public sealed class PlaceOrder(OrderDbContext db, TimeProvider clock)
{
    public async Task<Order> ExecuteAsync(PlaceOrderRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var order = new Order
        {
            Id = Guid.NewGuid(), CustomerId = request.CustomerId, Email = request.Email, Sku = request.Sku,
            Quantity = request.Quantity, Amount = request.Amount, Status = OrderStatus.Pending, CreatedAt = now, UpdatedAt = now,
        };
        db.Orders.Add(order);

        // TRANSACTIONAL OUTBOX: o evento entra na tabela OutboxMessages na MESMA transação do INSERT do pedido.
        // Ou os dois são gravados, ou nenhum. Nada de "salvei o pedido mas o evento se perdeu" (dual write).
        db.AddToOutbox(Exchanges.Events,
            new OrderCreated(order.Id, order.CustomerId, order.Email, order.Sku, order.Quantity, order.Amount, request.CardToken ?? "tok_visa"),
            order.Id, now);

        await db.SaveChangesAsync(ct);
        return order;
    }
}

/// <summary>Base para os handlers do OrderService: Inbox (idempotência) + mudança de estado + Outbox no mesmo SaveChanges.</summary>
public abstract class OrderEventHandler<TEvent>(OrderDbContext db, TimeProvider clock, ILogger logger) : IMessageHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    private const string Consumer = "order-service";
    protected OrderDbContext Db => db;
    protected ILogger Logger => logger;
    protected DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task HandleAsync(TEvent message, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct))
        {
            logger.LogInformation("Evento duplicado {Type} ({MessageId}) ignorado", context.Type, context.MessageId);
            return;
        }

        var order = await db.Orders.FindAsync([message.OrderId], ct)
                    ?? throw new InvalidOperationException($"Pedido {message.OrderId} não encontrado");
        Apply(order, message);
        order.UpdatedAt = Now;
        order.Version++;
        await db.SaveChangesAsync(ct);
    }

    protected abstract void Apply(Order order, TEvent message);

    protected void Cancel(Order order, string reason)
    {
        if (order.Status != OrderStatus.Pending)
        {
            logger.LogWarning("Pedido {OrderId} em {Status}: cancelamento ignorado", order.Id, order.Status);
            return;
        }

        order.Status = OrderStatus.Cancelled;
        order.CancellationReason = reason;
        db.AddToOutbox(Exchanges.Events, new OrderCancelled(order.Id, reason), order.Id, Now);
        logger.LogWarning("[COMPENSAÇÃO] Pedido {OrderId} cancelado: {Reason}", order.Id, reason);
    }
}

public sealed class StockOutOfStockHandler(OrderDbContext db, TimeProvider clock, ILogger<StockOutOfStockHandler> logger)
    : OrderEventHandler<StockOutOfStock>(db, clock, logger)
{
    protected override void Apply(Order order, StockOutOfStock e) =>
        Cancel(order, $"Sem estoque de {e.Sku}: solicitado {e.Requested}, disponível {e.Available}");
}

public sealed class PaymentFailedHandler(OrderDbContext db, TimeProvider clock, ILogger<PaymentFailedHandler> logger)
    : OrderEventHandler<PaymentFailed>(db, clock, logger)
{
    protected override void Apply(Order order, PaymentFailed e) => Cancel(order, $"Pagamento recusado: {e.Reason}");
}

public sealed class PaymentApprovedHandler(OrderDbContext db, TimeProvider clock, ILogger<PaymentApprovedHandler> logger)
    : OrderEventHandler<PaymentApproved>(db, clock, logger)
{
    protected override void Apply(Order order, PaymentApproved e)
    {
        if (order.Status != OrderStatus.Pending) return;
        order.Status = OrderStatus.Paid;
        order.PaymentId = e.PaymentId;
        Logger.LogInformation("Pedido {OrderId} PAGO (pivô ultrapassado)", order.Id);
    }
}

public sealed class InvoiceIssuedHandler(OrderDbContext db, TimeProvider clock, ILogger<InvoiceIssuedHandler> logger)
    : OrderEventHandler<InvoiceIssued>(db, clock, logger)
{
    protected override void Apply(Order order, InvoiceIssued e)
    {
        order.InvoiceNumber = e.InvoiceNumber;
        if (order.Status is OrderStatus.Paid or OrderStatus.Pending) order.Status = OrderStatus.Completed;
        Logger.LogInformation("Pedido {OrderId} CONCLUÍDO (NF {Invoice})", order.Id, e.InvoiceNumber);
    }
}
