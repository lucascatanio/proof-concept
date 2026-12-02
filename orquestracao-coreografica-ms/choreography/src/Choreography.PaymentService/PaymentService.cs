using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.PaymentService;

public enum PaymentStatus { Approved, Declined }

/// <summary>Projeção local construída a partir de OrderCreated (dados necessários para cobrar).</summary>
public sealed class PendingCharge
{
    public Guid OrderId { get; set; }
    public string CustomerId { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public string CardToken { get; set; } = "";
}

public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string CustomerId { get; set; } = "";
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; }
    public string? DeclineReason { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<PendingCharge> PendingCharges => Set<PendingCharge>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PendingCharge>(e =>
        {
            e.ToTable("PendingCharges");
            e.HasKey(x => x.OrderId);
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("Payments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.ApplyOutboxAndInbox();
    }
}

public static class FakeCardGateway
{
    public const decimal CardLimit = 20_000m;

    public static (bool Approved, string? Reason) Authorize(string cardToken, decimal amount) => cardToken switch
    {
        "tok_declined" => (false, "Cartão recusado pela operadora"),
        "tok_insufficient_funds" => (false, "Saldo insuficiente"),
        _ when amount > CardLimit => (false, $"Valor acima do limite do cartão ({CardLimit:C})"),
        _ => (true, null),
    };
}

public sealed class PaymentSimulationOptions
{
    public int ProcessingDelayMs { get; set; }
}

public sealed class OrderCreatedHandler(PaymentDbContext db) : IMessageHandler<OrderCreated>
{
    public const string Consumer = "payment-service";

    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct)) return;
        if (await db.PendingCharges.FindAsync([e.OrderId], ct) is null)
        {
            db.PendingCharges.Add(new PendingCharge
            {
                OrderId = e.OrderId, CustomerId = e.CustomerId, Sku = e.Sku, Quantity = e.Quantity,
                Amount = e.Amount, CardToken = e.CardToken,
            });
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>PIVÔ coreografado: cobra quando o estoque foi reservado e publica PaymentApproved/PaymentFailed via Outbox.</summary>
public sealed class StockReservedHandler(
    PaymentDbContext db,
    TimeProvider clock,
    PaymentSimulationOptions simulation,
    ILogger<StockReservedHandler> logger) : IMessageHandler<StockReserved>
{
    public async Task HandleAsync(StockReserved e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, OrderCreatedHandler.Consumer, ct)) return;
        if (await db.Payments.AnyAsync(p => p.OrderId == e.OrderId, ct)) { await db.SaveChangesAsync(ct); return; }

        // Consistência eventual: se a projeção ainda não chegou, falha => broker re-tenta mais tarde.
        var charge = await db.PendingCharges.FindAsync([e.OrderId], ct)
                     ?? throw new InvalidOperationException($"Dados de cobrança do pedido {e.OrderId} ainda não recebidos");

        if (simulation.ProcessingDelayMs > 0) await Task.Delay(simulation.ProcessingDelayMs, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var (approved, reason) = FakeCardGateway.Authorize(charge.CardToken, charge.Amount);
        var payment = new Payment
        {
            Id = Guid.NewGuid(), OrderId = e.OrderId, CustomerId = charge.CustomerId, Amount = charge.Amount,
            Status = approved ? PaymentStatus.Approved : PaymentStatus.Declined, DeclineReason = reason, CreatedAt = now,
        };
        db.Payments.Add(payment);

        object outcome = approved
            ? new PaymentApproved(e.OrderId, payment.Id, charge.CustomerId, charge.Sku, charge.Quantity, charge.Amount)
            : new PaymentFailed(e.OrderId, reason!);
        db.AddToOutbox(Exchanges.Events, outcome, e.OrderId, now);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Pagamento do pedido {OrderId}: {Status} {Reason}", e.OrderId, payment.Status, reason);
    }
}
