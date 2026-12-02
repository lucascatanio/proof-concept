namespace SagaPoC.BuildingBlocks.Outbox;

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
