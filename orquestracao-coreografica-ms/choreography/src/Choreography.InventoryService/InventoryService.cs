using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.InventoryService;

public sealed class Product
{
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Available { get; set; }
    public int Reserved { get; set; }
    public int Version { get; set; }
}

public enum ReservationStatus { Reserved, Released }

public sealed class Reservation
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public ReservationStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReleasedAt { get; set; }
}

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(e =>
        {
            e.ToTable("Products");
            e.HasKey(x => x.Sku);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        modelBuilder.Entity<Reservation>(e =>
        {
            e.ToTable("Reservations");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.ApplyOutboxAndInbox();
    }

    public static async Task SeedAsync(InventoryDbContext db)
    {
        if (await db.Products.AnyAsync()) return;
        db.Products.AddRange(
            new Product { Sku = "PS5", Name = "PlayStation 5", Available = 10 },
            new Product { Sku = "XBOX-SX", Name = "Xbox Series X", Available = 5 },
            new Product { Sku = "SWITCH-2", Name = "Nintendo Switch 2", Available = 0 });
        await db.SaveChangesAsync();
    }
}

/// <summary>
/// Reage a OrderCreated. Reserva (ou rejeita) e grava StockReserved/StockOutOfStock no Outbox
/// na mesma transação da baixa de estoque — sem dual write.
/// </summary>
public sealed class OrderCreatedHandler(InventoryDbContext db, TimeProvider clock, ILogger<OrderCreatedHandler> logger)
    : IMessageHandler<OrderCreated>
{
    public const string Consumer = "inventory-service";

    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct)) return;

        var now = clock.GetUtcNow().UtcDateTime;
        var product = await db.Products.FindAsync([e.Sku], ct);
        var available = product?.Available ?? 0;

        if (product is not null && available >= e.Quantity)
        {
            product.Available -= e.Quantity;
            product.Reserved += e.Quantity;
            product.Version++;
            var reservation = new Reservation
            {
                Id = Guid.NewGuid(), OrderId = e.OrderId, Sku = e.Sku, Quantity = e.Quantity,
                Status = ReservationStatus.Reserved, CreatedAt = now,
            };
            db.Reservations.Add(reservation);
            db.AddToOutbox(Exchanges.Events, new StockReserved(e.OrderId, reservation.Id, e.Sku, e.Quantity), e.OrderId, now);
            logger.LogInformation("Reservado {Qty}x {Sku} para {OrderId} (restam {Available})", e.Quantity, e.Sku, e.OrderId, product.Available);
        }
        else
        {
            db.AddToOutbox(Exchanges.Events, new StockOutOfStock(e.OrderId, e.Sku, e.Quantity, available), e.OrderId, now);
            logger.LogWarning("Sem estoque de {Sku} para {OrderId}: pedido {Qty}, disponível {Available}", e.Sku, e.OrderId, e.Quantity, available);
        }

        await db.SaveChangesAsync(ct); // estoque + reserva + outbox + inbox: UMA transação
    }
}

/// <summary>COMPENSAÇÃO coreografada: ao ouvir PaymentFailed, o próprio Inventory decide repor o estoque.</summary>
public sealed class PaymentFailedHandler(InventoryDbContext db, TimeProvider clock, ILogger<PaymentFailedHandler> logger)
    : IMessageHandler<PaymentFailed>
{
    public async Task HandleAsync(PaymentFailed e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, OrderCreatedHandler.Consumer, ct)) return;

        var now = clock.GetUtcNow().UtcDateTime;
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == e.OrderId, ct);
        if (reservation is { Status: ReservationStatus.Reserved })
        {
            var product = await db.Products.FindAsync([reservation.Sku], ct)
                          ?? throw new InvalidOperationException($"Produto {reservation.Sku} inexistente");
            product.Available += reservation.Quantity;
            product.Reserved -= reservation.Quantity;
            product.Version++;
            reservation.Status = ReservationStatus.Released;
            reservation.ReleasedAt = now;
            db.AddToOutbox(Exchanges.Events, new StockReleased(e.OrderId, reservation.Sku, reservation.Quantity), e.OrderId, now);
            logger.LogWarning("[COMPENSAÇÃO] Estoque reposto: +{Qty}x {Sku} (pedido {OrderId})", reservation.Quantity, reservation.Sku, e.OrderId);
        }

        await db.SaveChangesAsync(ct);
    }
}
