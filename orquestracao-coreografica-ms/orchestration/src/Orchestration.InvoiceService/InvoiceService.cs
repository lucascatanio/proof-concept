using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.InvoiceService;

public sealed class Invoice
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public string Number { get; set; } = "";
    public string CustomerId { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public DateTime IssuedAt { get; set; }
}

/// <summary>Histórico de tentativas de emissão (evidencia a política de retry).</summary>
public sealed class InvoiceAttempt
{
    public long Id { get; set; }
    public Guid OrderId { get; set; }
    public int Attempt { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
    public DateTime At { get; set; }
}

public sealed class InvoiceDbContext(DbContextOptions<InvoiceDbContext> options) : DbContext(options)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceAttempt> Attempts => Set<InvoiceAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.Entity<InvoiceAttempt>(e =>
        {
            e.ToTable("InvoiceAttempts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
        });
    }
}

public sealed class PrefeituraIndisponivelException(string message) : Exception(message);

/// <summary>Simula o webservice de NFS-e da prefeitura, com falhas controladas via <see cref="ChaosSwitch"/>.</summary>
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
/// TRANSAÇÃO RETENTÁVEL (pós-pivô). Em caso de falha, apenas responde InvoiceFailed:
/// a POLÍTICA de retry (quantas vezes, com qual backoff) é responsabilidade central do orquestrador.
/// </summary>
public sealed class IssueInvoiceHandler(
    InvoiceDbContext db,
    PrefeituraGateway prefeitura,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<IssueInvoiceHandler> logger) : IMessageHandler<IssueInvoice>
{
    public async Task HandleAsync(IssueInvoice cmd, MessageContext context, CancellationToken ct)
    {
        var existing = await db.Invoices.SingleOrDefaultAsync(i => i.OrderId == cmd.OrderId, ct);
        if (existing is not null)
        {
            await publisher.PublishAsync(Exchanges.Replies, new InvoiceIssued(cmd.SagaId, cmd.OrderId, existing.Number), cmd.SagaId, ct);
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var number = prefeitura.Emitir(cmd.OrderId);
            db.Invoices.Add(new Invoice
            {
                Id = Guid.NewGuid(), OrderId = cmd.OrderId, Number = number, CustomerId = cmd.CustomerId,
                Sku = cmd.Sku, Quantity = cmd.Quantity, Amount = cmd.Amount, IssuedAt = now,
            });
            db.Attempts.Add(new InvoiceAttempt { OrderId = cmd.OrderId, Attempt = cmd.Attempt, Success = true, At = now });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("NF {Number} emitida para {OrderId} (tentativa {Attempt})", number, cmd.OrderId, cmd.Attempt);
            await publisher.PublishAsync(Exchanges.Replies, new InvoiceIssued(cmd.SagaId, cmd.OrderId, number), cmd.SagaId, ct);
        }
        catch (PrefeituraIndisponivelException ex)
        {
            db.Attempts.Add(new InvoiceAttempt { OrderId = cmd.OrderId, Attempt = cmd.Attempt, Success = false, Error = ex.Message, At = now });
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Falha ao emitir NF de {OrderId} (tentativa {Attempt}): {Error}", cmd.OrderId, cmd.Attempt, ex.Message);
            await publisher.PublishAsync(Exchanges.Replies, new InvoiceFailed(cmd.SagaId, cmd.OrderId, ex.Message), cmd.SagaId, ct);
        }
    }
}
