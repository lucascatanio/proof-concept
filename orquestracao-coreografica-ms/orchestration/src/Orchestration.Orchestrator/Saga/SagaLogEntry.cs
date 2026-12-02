namespace Orchestration.Orchestrator.Saga;

/// <summary>Uma linha da timeline da saga (rastreabilidade centralizada).</summary>
public sealed class SagaLogEntry
{
    public long Id { get; set; }
    public Guid SagaId { get; set; }
    public DateTime At { get; set; }
    public string Step { get; set; } = "";
    public string Message { get; set; } = "";
}
