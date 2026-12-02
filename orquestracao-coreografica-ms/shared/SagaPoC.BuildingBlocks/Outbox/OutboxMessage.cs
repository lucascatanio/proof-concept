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
