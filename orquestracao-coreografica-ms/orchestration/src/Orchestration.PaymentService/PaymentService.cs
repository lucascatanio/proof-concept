using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.PaymentService;

public enum PaymentStatus { Approved, Declined }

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

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("Payments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique(); // no máximo UMA cobrança por pedido
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
}

/// <summary>Gateway de pagamento fake. Tokens de teste no estilo dos PSPs reais.</summary>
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
    /// <summary>Latência artificial da "adquirente" — útil para derrubar o orquestrador no meio do fluxo.</summary>
    public int ProcessingDelayMs { get; set; }
}

/// <summary>
/// TRANSAÇÃO PIVÔ. Idempotência é crítica aqui: um comando reenviado NUNCA pode cobrar duas vezes.
/// O índice único em OrderId + a verificação prévia garantem isso.
/// </summary>
public sealed class ProcessPaymentHandler(
    PaymentDbContext db,
    IMessagePublisher publisher,
    TimeProvider clock,
    PaymentSimulationOptions simulation,
    ILogger<ProcessPaymentHandler> logger) : IMessageHandler<ProcessPayment>
{
    public async Task HandleAsync(ProcessPayment cmd, MessageContext context, CancellationToken ct)
    {
        var payment = await db.Payments.SingleOrDefaultAsync(p => p.OrderId == cmd.OrderId, ct);
        if (payment is null)
        {
            if (simulation.ProcessingDelayMs > 0)
                await Task.Delay(simulation.ProcessingDelayMs, ct);

            var (approved, reason) = FakeCardGateway.Authorize(cmd.CardToken, cmd.Amount);
            payment = new Payment
            {
                Id = Guid.NewGuid(), OrderId = cmd.OrderId, CustomerId = cmd.CustomerId, Amount = cmd.Amount,
                Status = approved ? PaymentStatus.Approved : PaymentStatus.Declined, DeclineReason = reason,
                CreatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Pagamento do pedido {OrderId}: {Status} {Reason}", cmd.OrderId, payment.Status, reason);
        }
        else
        {
            logger.LogInformation("Pagamento do pedido {OrderId} já processado ({Status}); reenviando resposta sem nova cobrança", cmd.OrderId, payment.Status);
        }

        ISagaMessage reply = payment.Status == PaymentStatus.Approved
            ? new PaymentApproved(cmd.SagaId, cmd.OrderId, payment.Id)
            : new PaymentFailed(cmd.SagaId, cmd.OrderId, payment.DeclineReason ?? "recusado");
        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }
}
