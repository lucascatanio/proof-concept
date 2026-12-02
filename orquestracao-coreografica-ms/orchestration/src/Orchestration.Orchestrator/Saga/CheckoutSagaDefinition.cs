using Orchestration.Contracts;
using Commands = Orchestration.Contracts;

namespace Orchestration.Orchestrator.Saga;

/// <summary>
/// Definição EXPLÍCITA da saga de checkout. É a única fonte de verdade sobre a ordem dos passos,
/// o tipo de cada transação, qual compensação desfaz qual passo e qual comando cada passo envia.
/// Incluir um passo novo = declarar um <see cref="StepDefinition"/> e posicioná-lo em <see cref="ForwardSteps"/>.
/// </summary>
public static class CheckoutSagaDefinition
{
    // ═════════════ Transações COMPENSÁVEIS (antes do pivô) ═════════════
    public static readonly StepDefinition CreateOrder =
        new(SagaStep.CreateOrder, StepKind.Compensable, SagaStep.CompensateCancelOrder, "Criar pedido (compensação: cancelar pedido)",
            s => new Commands.CreateOrder(s.Id, s.OrderId, s.CustomerId, s.Sku, s.Quantity, s.Amount));

    public static readonly StepDefinition ReserveStock =
        new(SagaStep.ReserveStock, StepKind.Compensable, SagaStep.CompensateReleaseStock, "Reservar estoque (compensação: repor estoque)",
            s => new Commands.ReserveStock(s.Id, s.OrderId, s.Sku, s.Quantity));

    // ═════════════ Transação PIVÔ (ponto de não retorno) ═════════════
    public static readonly StepDefinition ProcessPayment =
        new(SagaStep.ProcessPayment, StepKind.Pivot, null, "Cobrar pagamento — PONTO DE NÃO RETORNO",
            s => new Commands.ProcessPayment(s.Id, s.OrderId, s.CustomerId, s.Amount, s.CardToken));

    // ═════════════ Transações RETENTÁVEIS (depois do pivô) ═════════════
    public static readonly StepDefinition IssueInvoice =
        new(SagaStep.IssueInvoice, StepKind.Retryable, null, "Emitir nota fiscal (retry com backoff, nunca estorna pagamento)",
            s => new Commands.IssueInvoice(s.Id, s.OrderId, s.CustomerId, s.Sku, s.Quantity, s.Amount, s.StepAttempts));

    public static readonly StepDefinition NotifyCustomer =
        new(SagaStep.NotifyCustomer, StepKind.Retryable, null, "Notificar cliente (retry com backoff)", BuildNotification);

    // ═════════════ COMPENSAÇÕES (fluxo reverso) ═════════════
    public static readonly StepDefinition CompensateReleaseStock =
        new(SagaStep.CompensateReleaseStock, StepKind.Compensation, null, "Repor estoque (desfaz ReserveStock)",
            s => new Commands.ReleaseStock(s.Id, s.OrderId));

    public static readonly StepDefinition CompensateCancelOrder =
        new(SagaStep.CompensateCancelOrder, StepKind.Compensation, null, "Cancelar pedido (desfaz CreateOrder)",
            s => new Commands.CancelOrder(s.Id, s.OrderId, s.FailureReason ?? "compensação"));

    /// <summary>Ordem do fluxo "para frente".</summary>
    public static readonly IReadOnlyList<StepDefinition> ForwardSteps =
        [CreateOrder, ReserveStock, ProcessPayment, IssueInvoice, NotifyCustomer];

    public static readonly IReadOnlyList<StepDefinition> CompensationSteps =
        [CompensateReleaseStock, CompensateCancelOrder];

    private static readonly IReadOnlyList<StepDefinition> AllSteps = [.. ForwardSteps, .. CompensationSteps];

    public static StepDefinition Get(SagaStep step) =>
        AllSteps.FirstOrDefault(s => s.Step == step)
        ?? throw new ArgumentOutOfRangeException(nameof(step), step, "Passo terminal não possui definição");

    /// <summary>Próximo passo do fluxo "para frente" (derivado de <see cref="ForwardSteps"/>); null para compensações.</summary>
    public static SagaStep? Next(SagaStep step)
    {
        for (var i = 0; i < ForwardSteps.Count; i++)
        {
            if (ForwardSteps[i].Step == step)
                return i + 1 < ForwardSteps.Count ? ForwardSteps[i + 1].Step : SagaStep.Finished;
        }
        return null;
    }

    /// <summary>Após compensar, a mesma etapa de notificação avisa o cancelamento em vez da confirmação.</summary>
    private static ISagaMessage BuildNotification(CheckoutSaga s) =>
        s.Status == SagaStatus.Compensating || (!s.PivotPassed && s.FailureReason is not null)
            ? new SendNotification(s.Id, s.OrderId, s.CustomerId, s.Email, NotificationKind.OrderCancelled,
                $"Seu pedido {s.OrderId} foi cancelado: {s.FailureReason}", s.StepAttempts)
            : new SendNotification(s.Id, s.OrderId, s.CustomerId, s.Email, NotificationKind.OrderConfirmed,
                $"Pedido {s.OrderId} confirmado! NF {s.InvoiceNumber}", s.StepAttempts);
}
