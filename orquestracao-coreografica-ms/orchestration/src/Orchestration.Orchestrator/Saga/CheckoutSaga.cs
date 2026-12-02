namespace Orchestration.Orchestrator.Saga;

/// <summary>
/// Estado PERSISTIDO da saga (tabela "Sagas" no banco próprio do orquestrador).
/// Tudo que o orquestrador precisa para retomar o fluxo após uma queda está aqui.
/// </summary>
public sealed class CheckoutSaga
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }

    // Dados do checkout
    public string CustomerId { get; set; } = "";
    public string Email { get; set; } = "";
    public string Sku { get; set; } = "";
    public int Quantity { get; set; }
    public decimal Amount { get; set; }
    public string CardToken { get; set; } = "";

    // Máquina de estados
    public SagaStatus Status { get; set; }
    public SagaStep CurrentStep { get; set; }
    public bool PivotPassed { get; set; }

    /// <summary>Pilha de passos compensáveis concluídos — compensados em ordem REVERSA.</summary>
    public List<SagaStep> CompletedCompensableSteps { get; set; } = [];

    // Controle de retry / timeout / recuperação
    public int StepAttempts { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public DateTime? AwaitingReplySince { get; set; }
    public int TimeoutResends { get; set; }

    // Resultados
    public Guid? ReservationId { get; set; }
    public Guid? PaymentId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? FailureReason { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Token de concorrência otimista (dois eventos da mesma saga não sobrescrevem um ao outro).</summary>
    public int Version { get; set; }

    /// <summary>Linha do tempo da saga (rastreabilidade centralizada).</summary>
    public List<SagaLogEntry> Log { get; set; } = [];

    public bool IsTerminal => Status is SagaStatus.Completed or SagaStatus.Compensated or SagaStatus.RequiresManualIntervention;
}

public sealed class SagaLogEntry
{
    public long Id { get; set; }
    public Guid SagaId { get; set; }
    public DateTime At { get; set; }
    public string Step { get; set; } = "";
    public string Message { get; set; } = "";
}
