namespace Orchestration.Orchestrator.Saga;

/// <summary>
/// Classificação das transações de uma saga (Garcia-Molina &amp; Salem / Chris Richardson):
/// <list type="bullet">
///   <item><b>Compensable</b>: pode ser desfeita por uma transação de compensação. Ocorre ANTES do pivô.</item>
///   <item><b>Pivot</b>: ponto de não retorno (go/no-go). Se ela confirma, a saga obrigatoriamente vai até o fim.</item>
///   <item><b>Retryable</b>: ocorre DEPOIS do pivô; nunca falha "de verdade" — é re-tentada até concluir.</item>
/// </list>
/// </summary>
public enum StepKind { Compensable, Pivot, Retryable }

public enum SagaStep
{
    // Fluxo "para frente"
    CreateOrder,
    ReserveStock,
    ProcessPayment,
    IssueInvoice,
    NotifyCustomer,

    // Fluxo de compensação
    CompensateReleaseStock,
    CompensateCancelOrder,

    Finished,
}

public enum SagaStatus
{
    Running,
    Compensating,
    Completed,                   // caminho feliz concluído
    Compensated,                 // falhou antes do pivô e todas as compensações foram executadas
    RequiresManualIntervention,  // pós-pivô: tentativas esgotadas. Pagamento NÃO é estornado automaticamente.
}

public sealed record StepDefinition(SagaStep Step, StepKind Kind, SagaStep? Compensation, string Description);

/// <summary>
/// Definição EXPLÍCITA da saga de checkout. É a única fonte de verdade sobre a ordem dos passos,
/// o tipo de cada transação e qual compensação desfaz qual passo.
/// </summary>
public static class CheckoutSagaDefinition
{
    // ═════════════ Transações COMPENSÁVEIS (antes do pivô) ═════════════
    public static readonly StepDefinition CreateOrder =
        new(SagaStep.CreateOrder, StepKind.Compensable, SagaStep.CompensateCancelOrder, "Criar pedido (compensação: cancelar pedido)");

    public static readonly StepDefinition ReserveStock =
        new(SagaStep.ReserveStock, StepKind.Compensable, SagaStep.CompensateReleaseStock, "Reservar estoque (compensação: repor estoque)");

    // ═════════════ Transação PIVÔ (ponto de não retorno) ═════════════
    public static readonly StepDefinition ProcessPayment =
        new(SagaStep.ProcessPayment, StepKind.Pivot, null, "Cobrar pagamento — PONTO DE NÃO RETORNO");

    // ═════════════ Transações RETENTÁVEIS (depois do pivô) ═════════════
    public static readonly StepDefinition IssueInvoice =
        new(SagaStep.IssueInvoice, StepKind.Retryable, null, "Emitir nota fiscal (retry com backoff, nunca estorna pagamento)");

    public static readonly StepDefinition NotifyCustomer =
        new(SagaStep.NotifyCustomer, StepKind.Retryable, null, "Notificar cliente (retry com backoff)");

    /// <summary>Ordem do fluxo "para frente".</summary>
    public static readonly IReadOnlyList<StepDefinition> ForwardSteps =
        [CreateOrder, ReserveStock, ProcessPayment, IssueInvoice, NotifyCustomer];

    public static StepDefinition Get(SagaStep step) =>
        ForwardSteps.FirstOrDefault(s => s.Step == step)
        ?? throw new ArgumentOutOfRangeException(nameof(step), step, "Passo de compensação/terminal não possui definição própria");

    public static bool IsCompensation(SagaStep step) =>
        step is SagaStep.CompensateReleaseStock or SagaStep.CompensateCancelOrder;

    public static SagaStep? Next(SagaStep step) => step switch
    {
        SagaStep.CreateOrder => SagaStep.ReserveStock,
        SagaStep.ReserveStock => SagaStep.ProcessPayment,
        SagaStep.ProcessPayment => SagaStep.IssueInvoice,
        SagaStep.IssueInvoice => SagaStep.NotifyCustomer,
        SagaStep.NotifyCustomer => SagaStep.Finished,
        _ => null,
    };
}
