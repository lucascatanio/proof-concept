using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.InvoiceService;

public sealed class Invoice
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Number { get; set; } = "";
    public string CustomerId { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public int FailedAttemptsBeforeSuccess { get; set; }
    public DateTime IssuedAt { get; set; }
}

public sealed class InvoiceDbContext(DbContextOptions<InvoiceDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.ApplyOutboxAndInbox();
    }
}

public sealed class PrefeituraIndisponivelException(string message) : Exception(message);

public sealed class PrefeituraGateway(ChaosSwitch chaos, TimeProvider clock)
{
    public string Emitir(Guid orderId)
    {
        if (chaos.ShouldFail())
            throw new PrefeituraIndisponivelException("Webservice da prefeitura indisponível (HTTP 503)");
        return $"NFSe-{clock.GetUtcNow():yyyy}-{Random.Shared.Next(100000, 999999)}";
    }
}

/// <summary>
/// RETENTÁVEL coreografado. Não há orquestrador para decidir retry: a política fica no CONSUMIDOR/BROKER.
/// Se a prefeitura falhar, a exceção sobe, a mensagem vai para "chor.invoice-service.retry" (TTL) e volta;
/// após N falhas vai para a DLQ (parking lot). Em NENHUM caso um evento de compensação é emitido —
/// o pagamento aprovado é preservado.
/// </summary>
public sealed class PaymentApprovedHandler(
    InvoiceDbContext db,
    PrefeituraGateway prefeitura,
    TimeProvider clock,
    ILogger<PaymentApprovedHandler> logger) : IMessageHandler<PaymentApproved>
{
    public const string Consumer = "invoice-service";

    public async Task HandleAsync(PaymentApproved e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct)) return;
        if (await db.Invoices.AnyAsync(i => i.OrderId == e.OrderId, ct)) { await db.SaveChangesAsync(ct); return; }

        // Lança PrefeituraIndisponivelException => nada é salvo (nem o Inbox) => a reentrega reprocessa.
        var number = prefeitura.Emitir(e.OrderId);

        var now = clock.GetUtcNow().UtcDateTime;
        db.Invoices.Add(new Invoice
        {
            Id = Guid.NewGuid(), OrderId = e.OrderId, Number = number, CustomerId = e.CustomerId, Sku = e.Sku,
            Quantity = e.Quantity, Amount = e.Amount, FailedAttemptsBeforeSuccess = context.RetryCount, IssuedAt = now,
        });
        db.AddToOutbox(Exchanges.Events, new InvoiceIssued(e.OrderId, number), e.OrderId, now);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("NF {Number} emitida para {OrderId} após {Failures} falha(s)", number, e.OrderId, context.RetryCount);
    }
}
