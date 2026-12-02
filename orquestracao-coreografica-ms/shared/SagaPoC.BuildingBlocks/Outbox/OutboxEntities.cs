using Microsoft.EntityFrameworkCore;

namespace SagaPoC.BuildingBlocks.Outbox;

/// <summary>
/// Linha da tabela <c>OutboxMessages</c>. É gravada NA MESMA TRANSAÇÃO que a mudança de estado de negócio;
/// um background worker a publica depois no broker (Transactional Outbox Pattern).
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }                 // vira o MessageId no broker (permite deduplicação no consumidor)
    public string Exchange { get; set; } = "";
    public string Type { get; set; } = "";       // também usado como routing key
    public Guid CorrelationId { get; set; }
    public string Payload { get; set; } = "";
    public DateTime OccurredAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Tabela <c>InboxMessages</c>: registra mensagens já processadas por um consumidor (consumidor idempotente).
/// O Outbox garante entrega "at-least-once"; o Inbox transforma isso em "efeito exactly-once".
/// </summary>
public sealed class InboxMessage
{
    public Guid MessageId { get; set; }
    public string Consumer { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime ProcessedAt { get; set; }
}

public interface IHasOutbox
{
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<InboxMessage> InboxMessages { get; }
}

public static class OutboxModelBuilderExtensions
{
    public static ModelBuilder ApplyOutboxAndInbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Exchange).HasMaxLength(200);
            e.Property(x => x.Type).HasMaxLength(200);
            e.HasIndex(x => new { x.ProcessedAt, x.OccurredAt });
        });
        modelBuilder.Entity<InboxMessage>(e =>
        {
            e.ToTable("InboxMessages");
            e.HasKey(x => new { x.MessageId, x.Consumer });
            e.Property(x => x.Consumer).HasMaxLength(200);
            e.Property(x => x.Type).HasMaxLength(200);
        });
        return modelBuilder;
    }
}
