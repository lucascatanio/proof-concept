using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.InventoryService;

public sealed class Product
{
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public int Available { get; set; }
    public int Reserved { get; set; }
    public int Version { get; set; }
}

public enum ReservationStatus { Reserved, Rejected, Released }

public sealed class Reservation
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public ReservationStatus Status { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReleasedAt { get; set; }
}

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Reservation> Reservations => Set<Reservation>();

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

public sealed class ReserveStockHandler(InventoryDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<ReserveStockHandler> logger)
    : IMessageHandler<ReserveStock>
{
    public async Task HandleAsync(ReserveStock cmd, MessageContext context, CancellationToken ct)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == cmd.OrderId, ct);

        if (reservation is null)
        {
            var product = await db.Products.FindAsync([cmd.Sku], ct);
            var available = product?.Available ?? 0;
            reservation = new Reservation
            {
                Id = Guid.NewGuid(), OrderId = cmd.OrderId, Sku = cmd.Sku, Quantity = cmd.Quantity,
                CreatedAt = clock.GetUtcNow().UtcDateTime,
            };

            if (product is not null && available >= cmd.Quantity)
            {
                product.Available -= cmd.Quantity;
                product.Reserved += cmd.Quantity;
                product.Version++;
                reservation.Status = ReservationStatus.Reserved;
                logger.LogInformation("Reservado {Qty}x {Sku} para {OrderId} (restam {Available})", cmd.Quantity, cmd.Sku, cmd.OrderId, product.Available);
            }
            else
            {
                // Registramos a rejeição para que reenvios respondam o mesmo resultado (idempotência).
                reservation.Status = ReservationStatus.Rejected;
                reservation.Reason = $"disponível: {available}";
                logger.LogWarning("Sem estoque de {Sku} para {OrderId}: pedido {Qty}, disponível {Available}", cmd.Sku, cmd.OrderId, cmd.Quantity, available);
            }

            db.Reservations.Add(reservation);
            await db.SaveChangesAsync(ct);
        }

        ISagaMessage reply = reservation.Status == ReservationStatus.Reserved
            ? new StockReserved(cmd.SagaId, cmd.OrderId, reservation.Id)
            : new StockOutOfStock(cmd.SagaId, cmd.OrderId, cmd.Sku, cmd.Quantity, await AvailableAsync(cmd.Sku, ct));
        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }

    private async Task<int> AvailableAsync(string sku, CancellationToken ct) =>
        (await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Sku == sku, ct))?.Available ?? 0;
}

/// <summary>COMPENSAÇÃO de ReserveStock: devolve as unidades ao estoque.</summary>
public sealed class ReleaseStockHandler(InventoryDbContext db, IMessagePublisher publisher, TimeProvider clock, ILogger<ReleaseStockHandler> logger)
    : IMessageHandler<ReleaseStock>
{
    public async Task HandleAsync(ReleaseStock cmd, MessageContext context, CancellationToken ct)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.OrderId == cmd.OrderId, ct);
        if (reservation is { Status: ReservationStatus.Reserved })
        {
            var product = await db.Products.FindAsync([reservation.Sku], ct)
                          ?? throw new InvalidOperationException($"Produto {reservation.Sku} inexistente");
            product.Available += reservation.Quantity;
            product.Reserved -= reservation.Quantity;
            product.Version++;
            reservation.Status = ReservationStatus.Released;
            reservation.ReleasedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            logger.LogWarning("[COMPENSAÇÃO] Estoque reposto: +{Qty}x {Sku} (pedido {OrderId})", reservation.Quantity, reservation.Sku, cmd.OrderId);
        }

        await publisher.PublishAsync(Exchanges.Replies, new StockReleased(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
